using System.Buffers.Binary;
using System.Runtime.InteropServices;

/// <summary>Event-driven WinMM duplex audio. O(samples) time, O(queued audio + one second) space.</summary>
internal sealed class NativeAudio : IDisposable
{
    private const int InputRate = 16000, SampleBytes = sizeof(short), BlocksPerSecond = 50;
    private const int InputBlock = InputRate * SampleBytes / BlocksPerSecond;
    private const int RecordBuffers = 8, PlayBuffers = 3;
    private const int FullVolume = 100;
    private readonly object gate = new();
    private readonly AutoResetEvent ready = new(false);
    private readonly Thread worker;
    private readonly Queue<ReadOnlyMemory<byte>> pending = new();
    private readonly byte[] capture = new byte[InputBlock];
    private ReadOnlyMemory<byte> remaining;
    private WaveDevice? microphone, speaker;
    private SpeechDetector detector = new();
    private byte[] frame = new byte[InputRate * SampleBytes];
    private int filled, volume = FullVolume;
    private const float MeterGain = 6f;
    private float playbackLevel;
    /// <summary>Peak RMS of the latest refill, including the user-selected software gain.</summary>
    internal float PlaybackLevel => Volatile.Read(ref playbackLevel);
    private bool disposed;

    public event Action<byte[]>? Frame;
    public event Action? BargeIn;
    public event Action<float>? Level;
    public event Action<Exception>? Failed;

    /// <summary>Software gain applied to future 20 ms playback blocks.</summary>
    internal bool IsPlaying { get {lock(gate) return speaker?.Busy==true || pending.Count>0 || !remaining.IsEmpty;} }
    public int Volume
    {
        get => Volatile.Read(ref volume);
        set => Volatile.Write(ref volume, Math.Clamp(value, 0, FullVolume));
    }

    /// <summary>Start an idle event pump without opening either audio endpoint.</summary>
    public NativeAudio()
    {
        worker = new Thread(PumpAudio) { IsBackground = true, Name = "EIKO WinMM" };
        worker.Start();
    }

    /// <summary>Open the default microphone and start a fresh capture sequence.</summary>
    public void StartMicrophone()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (microphone != null) return;
            filled = 0;
            detector = new();
            microphone = new WaveDevice(true, InputRate, ready);
        }
    }

    /// <summary>Release the microphone immediately and discard any partial frame.</summary>
    public void StopMicrophone()
    {
        lock (gate)
        {
            microphone?.Dispose();
            microphone = null;
            filled = 0;
        }
    }

    /// <summary>Enqueue a gateway PCM WAV packet. A new sample rate starts a new stream.</summary>
    public void Play(byte[] wav)
    {
        var (rate, samples) = ParseWave(wav);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (samples.IsEmpty) return;
            if (speaker != null && speaker.Rate != rate) Interrupt();
            speaker ??= new WaveDevice(false, rate, ready);
            pending.Enqueue(samples);
            ready.Set();
        }
    }

    /// <summary>Cancel both driver buffers and pending packets.</summary>
    public void Interrupt()
    {
        lock (gate)
        {
            pending.Clear();
            Volatile.Write(ref playbackLevel, 0);
            remaining = default;
            speaker?.Dispose();
            speaker = null;
        }
    }

    /// <summary>Close devices before releasing their shared notification handle.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            try { StopMicrophone(); }
            finally
            {
                try { Interrupt(); }
                finally { ready.Set(); }
            }
        }
        if (Thread.CurrentThread != worker) worker.Join();
    }

    /// <summary>Drain coalesced notifications and dispatch user callbacks outside the device lock.</summary>
    private void PumpAudio()
    {
        using (ready)
        {
            while (true)
            {
                ready.WaitOne();
                try
                {
                    while (ReadBlock(out float energy, out bool onset, out byte[]? complete))
                    {
                        if (onset) BargeIn?.Invoke();
                        Level?.Invoke(Math.Min(1, energy * MeterGain));
                        if (complete != null) Frame?.Invoke(complete);
                    }
                }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceError(error.ToString());
                    Failed?.Invoke(error);
                }
                lock (gate) if (disposed) return;
            }
        }
    }

    /// <summary>Replenish output, consume a single microphone block and detect interruptions.</summary>
    private bool ReadBlock(out float energy, out bool onset, out byte[]? complete)
    {
        lock (gate)
        {
            onset = false;
            complete = null;
            energy = 0;
            if (disposed) return false;
            FillPlayback();
            int count = microphone?.Read(capture) ?? 0;
            if (count == 0) return false;
            var recorded = capture.AsSpan(0, count);
            complete = AssembleFrame(recorded);
            energy = MeasureEnergy(recorded);
            onset = detector.Detect(energy, count / SampleBytes) && speaker?.Busy == true;
            if (onset) Interrupt();
            return true;
        }
    }

    /// <summary>Keep up to three 20 ms blocks queued without changing Windows mixer settings.</summary>
    private void FillPlayback()
    {
        if (speaker == null) return;
        speaker.Reclaim();
        float peak = 0;
        bool wrote = false;
        while (speaker.HasRoom)
        {
            if (remaining.IsEmpty && !pending.TryDequeue(out remaining)) break;
            int length = Math.Min(remaining.Length, speaker.BlockSize);
            var block = remaining.Span[..length];
            int gain = Volume;
            speaker.Write(block, gain);
            peak = Math.Max(peak, MeasureEnergy(block) * gain / FullVolume);
            wrote = true;
            remaining = remaining[length..];
        }
        if (wrote || !speaker.Busy) Volatile.Write(ref playbackLevel, Math.Min(1, peak * MeterGain));
    }

    /// <summary>Preserve leftovers across partial device reads and transfer full frames by ownership.</summary>
    private byte[]? AssembleFrame(ReadOnlySpan<byte> samples)
    {
        int take = Math.Min(frame.Length - filled, samples.Length);
        samples[..take].CopyTo(frame.AsSpan(filled));
        filled += take;
        if (filled < frame.Length) return null;
        byte[] complete = frame;
        frame = new byte[complete.Length];
        samples[take..].CopyTo(frame);
        filled = samples.Length - take;
        return complete;
    }

    /// <summary>Compute normalized root mean square for signed PCM16.</summary>
    private static float MeasureEnergy(ReadOnlySpan<byte> samples)
    {
        var values = MemoryMarshal.Cast<byte, short>(samples);
        long power = 0;
        foreach (short value in values) power += value * value;
        return (float)(Math.Sqrt((double)power / values.Length) / -(double)short.MinValue);
    }

    /// <summary>Track ambient noise and latch one onset until 220 ms of silence.</summary>
    private sealed class SpeechDetector
    {
        private const int OnsetSamples = InputRate * 80 / 1000, ReleaseSamples = InputRate * 220 / 1000;
        private float floor = 0.002f;
        private int voiced, quiet;
        private bool talking;

        /// <summary>Match the original client's adaptive 80 ms voice gate.</summary>
        public bool Detect(float energy, int samples)
        {
            bool loud = energy > Math.Max(0.009f, floor * 3.2f);
            if (!loud) floor += 0.04f * (Math.Min(0.025f, energy) - floor);
            voiced = loud ? Math.Min(OnsetSamples, voiced + samples) : Math.Max(0, voiced - samples * 3 / 2);
            quiet = loud ? 0 : Math.Min(ReleaseSamples, quiet + samples);
            if (quiet >= ReleaseSamples) talking = false;
            if (talking || voiced < OnsetSamples) return false;
            talking = true;
            return true;
        }
    }

    /// <summary>Walk RIFF chunks including optional metadata and word padding.</summary>
    private static (int Rate, ReadOnlyMemory<byte> Samples) ParseWave(byte[] wav)
    {
        ReadOnlySpan<byte> bytes = wav;
        if (bytes.Length < 12 || !bytes.StartsWith("RIFF"u8) || !bytes[8..].StartsWith("WAVE"u8))
            throw new InvalidDataException("Expected a RIFF WAV packet.");
        int rate = 0;
        for (int offset = 12; offset <= bytes.Length - 8;)
        {
            var tag = bytes.Slice(offset, 4);
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes[(offset + 4)..]);
            offset += 8;
            if (size < 0 || size > bytes.Length - offset) throw new InvalidDataException("Truncated WAV chunk.");
            if (tag.SequenceEqual("fmt "u8)) rate = ReadRate(bytes.Slice(offset, size));
            if (tag.SequenceEqual("data"u8) && rate > 0 && size % SampleBytes == 0)
                return (rate, wav.AsMemory(offset, size));
            offset += size + (size & 1);
        }
        throw new InvalidDataException("Missing PCM16 payload.");
    }

    /// <summary>Accept only mono PCM16 at a supported speech or music sample rate.</summary>
    private static int ReadRate(ReadOnlySpan<byte> format)
    {
        if (format.Length < 16 || BinaryPrimitives.ReadUInt16LittleEndian(format) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(format[2..]) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(format[14..]) != 16)
            throw new InvalidDataException("Expected mono PCM16.");
        int rate = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
        return rate is >= 8000 and <= 192000 ? rate : throw new InvalidDataException("Invalid sample rate.");
    }

    /// <summary>Single-direction WinMM ring. All operations run under the owner's lock.</summary>
    private sealed class WaveDevice : IDisposable
    {
        private const uint Mapper = uint.MaxValue, CallbackEvent = 0x50000, Done = 1;
        private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();
        private static readonly int FlagsOffset = Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.Flags)).ToInt32();
        private static readonly int LengthOffset = Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.Length)).ToInt32();
        private readonly bool input;
        private readonly nint[] headers;
        private readonly byte[] scratch;
        private nint handle;
        private int first, queued;

        public int Rate { get; }
        public int BlockSize => scratch.Length;
        public bool HasRoom => queued < headers.Length;
        public bool Busy => queued > 0;
        private bool Completed => Busy && (Marshal.ReadInt32(headers[first], FlagsOffset) & Done) != 0;

        /// <summary>Prepare a fixed ring and prime the capture endpoint when requested.</summary>
        public WaveDevice(bool record, int rate, AutoResetEvent signal)
        {
            input = record;
            Rate = rate;
            scratch = new byte[rate / BlocksPerSecond * SampleBytes];
            headers = new nint[input ? RecordBuffers : PlayBuffers];
            var format = new WaveFormat(rate);
            nint callback = signal.SafeWaitHandle.DangerousGetHandle();
            Check(input ? waveInOpen(out handle, Mapper, ref format, callback, 0, CallbackEvent)
                        : waveOutOpen(out handle, Mapper, ref format, callback, 0, CallbackEvent), "open");
            try
            {
                for (int i = 0; i < headers.Length; i++) PrepareBuffer(i);
                if (input) Check(waveInStart(handle), "start");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Keep header and sample storage together at a stable unmanaged address.</summary>
        private void PrepareBuffer(int index)
        {
            nint pointer = Marshal.AllocHGlobal(HeaderSize + BlockSize);
            var header = new WaveHeader { Samples = pointer + HeaderSize, Length = BlockSize };
            Marshal.StructureToPtr(header, pointer, false);
            uint status = input ? waveInPrepareHeader(handle, pointer, HeaderSize)
                                : waveOutPrepareHeader(handle, pointer, HeaderSize);
            if (status != 0) Marshal.FreeHGlobal(pointer);
            Check(status, "prepare");
            headers[index] = pointer;
            if (input) QueueCapture(pointer);
        }

        /// <summary>Return a prepared capture buffer to the driver.</summary>
        private void QueueCapture(nint pointer)
        {
            Check(waveInAddBuffer(handle, pointer, HeaderSize), "capture");
            queued++;
        }

        /// <summary>Copy the oldest completed microphone block and immediately requeue it.</summary>
        public int Read(byte[] destination)
        {
            if (!Completed) return 0;
            nint pointer = headers[first];
            var header = Marshal.PtrToStructure<WaveHeader>(pointer);
            int count = Math.Clamp(header.Recorded, 0, BlockSize) & ~1;
            Marshal.Copy(header.Samples, destination, 0, count);
            AdvanceRing();
            QueueCapture(pointer);
            return count;
        }

        /// <summary>Copy and scale only this application's PCM samples.</summary>
        public void Write(ReadOnlySpan<byte> samples, int gain)
        {
            nint pointer = headers[(first + queued) % headers.Length];
            samples.CopyTo(scratch);
            if (gain != FullVolume)
            {
                foreach (ref short value in MemoryMarshal.Cast<byte, short>(scratch.AsSpan(0, samples.Length)))
                    value = (short)(value * gain / FullVolume);
            }
            Marshal.Copy(scratch, 0, pointer + HeaderSize, samples.Length);
            Marshal.WriteInt32(pointer, LengthOffset, samples.Length);
            Check(waveOutWrite(handle, pointer, HeaderSize), "write");
            queued++;
        }

        /// <summary>Release all completed output slots for reuse.</summary>
        public void Reclaim()
        {
            while (Completed) AdvanceRing();
        }

        /// <summary>Move the ring head past one completed slot.</summary>
        private void AdvanceRing()
        {
            first = (first + 1) % headers.Length;
            queued--;
        }

        /// <summary>Return driver-owned buffers before freeing native memory.</summary>
        public void Dispose()
        {
            if (handle == 0) return;
            Check(input ? waveInReset(handle) : waveOutReset(handle), "reset");
            for (int i = 0; i < headers.Length; i++)
            {
                nint pointer = headers[i];
                if (pointer == 0) continue;
                Check(input ? waveInUnprepareHeader(handle, pointer, HeaderSize)
                            : waveOutUnprepareHeader(handle, pointer, HeaderSize), "unprepare");
                Marshal.FreeHGlobal(pointer);
                headers[i] = 0;
            }
            Check(input ? waveInClose(handle) : waveOutClose(handle), "close");
            handle = 0;
        }

        /// <summary>Report the failing endpoint, operation and multimedia result code.</summary>
        private void Check(uint status, string operation)
        {
            if (status != 0)
                throw new InvalidOperationException($"WinMM {(input ? "microphone" : "speaker")} {operation} ({status})");
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat(int rate)
        {
            public ushort Encoding = 1, Channels = 1;
            public int Rate = rate, BytesPerSecond = rate * SampleBytes;
            public ushort Alignment = SampleBytes, Bits = 16, Extra = 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            public nint Samples;
            public int Length, Recorded;
            public nuint User;
            public uint Flags, Loops;
            public nint Next, Reserved;
        }

        private const string Library = "winmm.dll";
        [DllImport(Library)] private static extern uint waveInOpen(out nint handle, uint device, ref WaveFormat format, nint callback, nint instance, uint flags);
        [DllImport(Library)] private static extern uint waveOutOpen(out nint handle, uint device, ref WaveFormat format, nint callback, nint instance, uint flags);
        [DllImport(Library)] private static extern uint waveInPrepareHeader(nint handle, nint header, int size);
        [DllImport(Library)] private static extern uint waveOutPrepareHeader(nint handle, nint header, int size);
        [DllImport(Library)] private static extern uint waveInUnprepareHeader(nint handle, nint header, int size);
        [DllImport(Library)] private static extern uint waveOutUnprepareHeader(nint handle, nint header, int size);
        [DllImport(Library)] private static extern uint waveInStart(nint handle);
        [DllImport(Library)] private static extern uint waveInAddBuffer(nint handle, nint header, int size);
        [DllImport(Library)] private static extern uint waveOutWrite(nint handle, nint header, int size);
        [DllImport(Library)] private static extern uint waveInReset(nint handle);
        [DllImport(Library)] private static extern uint waveOutReset(nint handle);
        [DllImport(Library)] private static extern uint waveInClose(nint handle);
        [DllImport(Library)] private static extern uint waveOutClose(nint handle);
    }
}
