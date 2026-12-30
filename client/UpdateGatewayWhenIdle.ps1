# One-shot upgrade of this project's gateway only. Leave active WebSockets and the model alone.
param([Parameter(Mandatory=$true)][int]$GatewayId,[switch]$CheckOnly)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$target=Get-CimInstance Win32_Process -Filter "ProcessId=$GatewayId"
if (!$target -or $target.CommandLine -notmatch 'python.exe"? -B gateway\.py$') {throw "Unexpected gateway"}
$python=$target.ExecutablePath
Set-Location $root
& $python -B -c "import gateway,actions;print('Registered tools:',len(actions.TOOLS))"
if ($LASTEXITCODE) { throw "Gateway preflight failed" }

function Test-EikoIdle {
    $active=[Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpConnections()
    if ($active | Where-Object {$_.LocalEndPoint.Port -eq 8797 -and $_.State -eq 'Established'}) {return $false}
    $live=Invoke-RestMethod -Uri 'http://127.0.0.1:19095/live' -TimeoutSec 4
    return $live.engine -eq 'comni' -and $live.status -eq 'ok' -and $live.sessions -eq 0
}

function Test-EikoOwner {
    $worker=Get-CimInstance Win32_Process -Filter "ProcessId=$GatewayId"
    if (!$worker -or $worker.CreationDate -ne $target.CreationDate) {return $false}
    $listener=Get-NetTCPConnection -LocalPort 8797 -State Listen -ErrorAction SilentlyContinue
    if ($listener.OwningProcess -ne $GatewayId) {return $false}
    return (& $python -B -c "import pathlib,psutil; print(int(pathlib.Path(psutil.Process($GatewayId).cwd()).resolve()==pathlib.Path.cwd().resolve()))") -eq '1'
}

if (!(Test-EikoOwner)) {throw "Gateway owner or directory changed"}
if ($CheckOnly) {Write-Output "Idle: $(Test-EikoIdle)"; exit 0}
Write-Output "Waiting for current call to end"
do {
    Start-Sleep -Seconds 2
    if (!(Get-Process -Id $GatewayId -ErrorAction SilentlyContinue)) {exit 0}
} until (Test-EikoIdle)
if (!(Test-EikoOwner) -or !(Test-EikoIdle)) {throw "Conditions changed. No switch"}
Stop-Process -Id $GatewayId
Start-Sleep -Seconds 1
if (Get-Process -Id $GatewayId -ErrorAction SilentlyContinue) {throw "Old worker still present"}
if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains 8797) {throw "Port busy"}
$worker=Start-Process -FilePath $python -ArgumentList '-B','gateway.py' -WorkingDirectory $root -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 4
if ($worker.HasExited) {throw "New gateway exited"}
$probe=Invoke-RestMethod -Uri 'http://127.0.0.1:8797/resources' -TimeoutSec 5
if (!$probe.ram_total) {throw "Could not verify gateway"}
Write-Output "Updated and ready. PID $($worker.Id)"
