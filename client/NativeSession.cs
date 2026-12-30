using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

/// <summary>One local duplex call. Linear time per packet, bounded queue and receive buffer.</summary>
internal sealed class NativeSession : IDisposable
{
    private const int MaximumPacketBytes = 2 << 20;
    private const int ReceiveBlockBytes = 32 * 1024;
    private const int QueueCapacity = 4;
    private const string Origin = "http://127.0.0.1:8797";
    private static readonly Uri Endpoint = new("ws://127.0.0.1:8797/live");
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(10);
    private readonly ClientWebSocket socket = new();
    private readonly record struct Outbound(byte[] Payload, int? Generation);
    private int generation;
    private readonly Channel<Outbound> outgoing = Channel.CreateBounded<Outbound>(
        new BoundedChannelOptions(QueueCapacity) { SingleReader = true });
    private int started;
    private int stopped;

    public event Action<JsonElement>? Packet;
    public event Action<string>? Closed;

    /// <summary>Send the handshake before starting either background loop.</summary>
    public async Task ConnectAsync(bool logAudio=false, bool followWindow=false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref stopped) != 0, this);
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("本次连接已启动。");
        try
        {
            socket.Options.Proxy = null;
            socket.Options.SetRequestHeader("Origin", Origin);
            using var timeout = new CancellationTokenSource(NetworkTimeout);
            await socket.ConnectAsync(Endpoint, timeout.Token).ConfigureAwait(false);
            await SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = "start", log_audio = logAudio, follow_window = followWindow })).ConfigureAwait(false);
            _ = Task.Run(() => RunAsync(ReadPacketsAsync));
            _ = Task.Run(() => RunAsync(WritePacketsAsync));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Submit a user-authored command.</summary>
    public void Submit(string text) => Enqueue(new { type = "command", text }, true);

    /// <summary>Serialize the PCM immediately as Base64, before the capture buffer is reused.</summary>
    public void PushFrame(byte[] pcm, string jpeg = "") =>
        Enqueue(new { type = "chunk", audio = pcm, image = jpeg }, true);

    /// <summary>Only explicit cancellation stops the running jobs.</summary>
    public void Interrupt(bool cancel)
    {
        if (cancel) Interlocked.Increment(ref generation);
        Enqueue(new { type = cancel ? "interrupt" : "barge", hold = cancel });
    }

    /// <summary>Resume only following an explicit microphone activation.</summary>
    public void FollowWindow(bool enabled) => Enqueue(new {type="follow_window", enabled});

    public void Resume() => Enqueue(new { type = "resume" }, true);

    /// <summary>Bind approval or cancellation to the displayed revision.</summary>
    public void Decide(string id, int revision, bool confirm) =>
        Enqueue(new { type = "decision", id, revision, action = confirm ? "confirm" : "cancel" }, confirm);

    /// <summary>Close the remote workspace for this call.</summary>
    public void ResetWorkspace() => Enqueue(new { type = "reset_workspace" });

    /// <summary>Fail visibly on congestion so stale audio cannot accumulate.</summary>
    private void Enqueue<T>(T message, bool revocable = false)
    {
        if (Volatile.Read(ref stopped) != 0) return;
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message);
        if (payload.Length >= MaximumPacketBytes)
            Stop("发送内容过大，请重新连接。");
        else if (!outgoing.Writer.TryWrite(new(payload, revocable ? Volatile.Read(ref generation) : null)))
            Stop("发送积压，请重新连接。");
    }

    /// <summary>Observe both loops and terminate the sibling on EOF or failure.</summary>
    private async Task RunAsync(Func<Task> operation)
    {
        string reason = "连接已断开，请检查本地服务后重试。";
        try
        {
            await operation().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            reason = "本地服务通信超时。";
        }
        catch (Exception error)
        {
            reason = $"本地连接中断，{error.Message}";
        }
        Stop(reason);
    }

    /// <summary>Use exactly one sender for the lifetime of the stream.</summary>
    private async Task WritePacketsAsync()
    {
        await foreach (var packet in outgoing.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (Volatile.Read(ref stopped) != 0) return;
            if (packet.Generation is int stamp && stamp != Volatile.Read(ref generation)) continue;
            await SendAsync(packet.Payload).ConfigureAwait(false);
        }
    }

    /// <summary>Limit the duration of an in-flight write.</summary>
    private async Task SendAsync(byte[] payload)
    {
        using var timeout = new CancellationTokenSource(NetworkTimeout);
        await socket.SendAsync(payload.AsMemory(), WebSocketMessageType.Text, true, timeout.Token)
            .ConfigureAwait(false);
    }

    /// <summary>Reassemble fragmented UTF-8 packets and publish independently owned JSON.</summary>
    private async Task ReadPacketsAsync()
    {
        byte[] block = new byte[ReceiveBlockBytes];
        using var buffer = new MemoryStream();
        while (Volatile.Read(ref stopped) == 0)
        {
            var fragment = await socket.ReceiveAsync(block.AsMemory(), CancellationToken.None).ConfigureAwait(false);
            if (fragment.MessageType == WebSocketMessageType.Close) return;
            if (fragment.MessageType != WebSocketMessageType.Text)
                throw new InvalidDataException("本地服务返回了非文本消息。");
            if (buffer.Length + fragment.Count > MaximumPacketBytes)
                throw new InvalidDataException("本地服务返回的消息过大。");
            buffer.Write(block, 0, fragment.Count);
            if (!fragment.EndOfMessage) continue;
            using var document = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
            if (Volatile.Read(ref stopped) == 0) Packet?.Invoke(document.RootElement.Clone());
            buffer.SetLength(0);
        }
    }

    /// <summary>Abort outstanding I/O once, suppressing notifications for intentional disposal.</summary>
    private void Stop(string? reason)
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        outgoing.Writer.TryComplete();
        socket.Dispose();
        if (reason != null) Closed?.Invoke(reason);
    }

    /// <summary>End the call without blocking the UI thread.</summary>
    public void Dispose() => Stop(null);
}
