# Decode a caller-supplied image in memory. No desktop or clipboard access.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
[void][Windows.Storage.Streams.InMemoryRandomAccessStream,Windows.Storage.Streams,ContentType=WindowsRuntime]
[void][Windows.Graphics.Imaging.BitmapDecoder,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
[void][Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
$bridge=[System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation'+[char]96+'1'
} | Select-Object -First 1
function Wait-Operation($operation,[type]$resultType) {
    $task=$bridge.MakeGenericMethod($resultType).Invoke($null,@($operation))
    $task.GetAwaiter().GetResult()
}
$stream=[Windows.Storage.Streams.InMemoryRandomAccessStream]::new()
$bytes=[Convert]::FromBase64String([Console]::ReadLine())
$writer=[System.IO.WindowsRuntimeStreamExtensions]::AsStreamForWrite($stream)
$writer.Write($bytes,0,$bytes.Length)
$writer.Flush()
$stream.Seek(0)
$decoder=Wait-Operation ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
$bitmap=Wait-Operation ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
$reader=[Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
$result=Wait-Operation ($reader.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::WriteLine($result.Text)
$bitmap.Dispose()
$writer.Dispose()
$stream.Dispose()
