# One-time deployment. Never disconnect an active WebSocket or launch a second model.
param([int]$OldClient,[int]$OldRelay,[switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$homeRoot = if ($env:EIKO_RESEARCH_MAP) { Split-Path $env:EIKO_RESEARCH_MAP -Parent } else { 'F:\研究\stream-memory-lab' }
$desktop = Join-Path $homeRoot 'EIKO.exe'
$client = Get-Process -Id $OldClient -ErrorAction SilentlyContinue
if ($client -and $client.Path -ne $desktop) { throw 'Unexpected client path' }
$relay = Get-CimInstance Win32_Process -Filter "ProcessId=$OldRelay"
if ($relay -and $relay.CommandLine -notmatch 'python.exe"? -B gateway\.py$') { throw 'Unexpected gateway path' }
if ($CheckOnly) { Write-Output 'Checked process identities. No changes.'; exit 0 }
if ($client) { $client.WaitForExit() }
if (Get-Process -Name EIKO -ErrorAction SilentlyContinue) { throw 'A new client is already running' }
& (Join-Path $homeRoot 'configs\publish-eiko.ps1')
if ($LASTEXITCODE) { throw 'Publish failed' }
if ($relay) {
    $worker = Get-CimInstance Win32_Process -Filter "ProcessId=$OldRelay"
    if ($worker -and $worker.CreationDate -ne $relay.CreationDate) { throw 'Gateway changed' }
    if ($worker) {
        $live = Invoke-RestMethod 'http://127.0.0.1:19095/live' -TimeoutSec 4
        if ($live.sessions -ne 0 -or $live.engine -ne 'comni') { throw 'Engine still in use' }
        $sockets = Get-NetTCPConnection -LocalPort 8797
        if (($sockets | Where-Object State -eq Listen).OwningProcess -ne $OldRelay) { throw 'Unexpected listener' }
        if ($sockets | Where-Object State -eq Established) { throw 'Active call' }
        Stop-Process -Id $OldRelay
        Start-Sleep -Seconds 2
    }
}
if (Get-Process -Id $OldRelay -ErrorAction SilentlyContinue) { throw 'Old gateway still running' }
if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains 8797) { throw 'Port in use' }
Start-Process -FilePath $desktop -WorkingDirectory (Split-Path $desktop)
