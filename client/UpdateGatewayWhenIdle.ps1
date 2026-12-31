# One-shot upgrade of this project's gateway and optionally its verified idle WSL engine.
param([Parameter(Mandatory=$true)][int]$GatewayId,[switch]$CheckOnly,[int]$EngineId=0)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$target=Get-CimInstance Win32_Process -Filter "ProcessId=$GatewayId"
if (!$target -or $target.CommandLine -notmatch 'python.exe"? -B gateway\.py\s*$') {throw "Unexpected gateway"}
$python=$target.ExecutablePath
Set-Location $root
& $python -B -c "import gateway;from backend import actions;print('Registered tools:',len(actions.TOOLS))"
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

$distro=& $python -B -c "from backend.paths import DISTRO;print(DISTRO)"
if ($LASTEXITCODE) {throw 'Cannot resolve WSL settings'}
$distribution=@()
if ($distro) {$distribution=@('-d',$distro)}
function Get-EngineIdentity {
    $directory=& wsl.exe @distribution --cd "$root" -- pwd
    $location=& wsl.exe @distribution -- readlink "/proc/$EngineId/cwd"
    $binary=& wsl.exe @distribution -- readlink "/proc/$EngineId/exe"
    $arguments=& wsl.exe @distribution -- ps -p "$EngineId" -o args=
    $probe=@(& wsl.exe @distribution --cd "$root" -- bash ./inference.sh --check)
    if ($LASTEXITCODE -or $probe[0] -notmatch '^Server: (.+)$') {throw 'Cannot resolve engine'}
    $expected=& wsl.exe @distribution --cd "$root" -- readlink -f -- $Matches[1]
    if (!$expected -or !$directory -or $location -ne $directory -or ($binary -replace ' \(deleted\)$','') -cne $expected -or
        $arguments -notmatch 'MiniCPM-o-5_5-Q4_K_M\.gguf .*--port 19095\b') {throw 'Unknown engine'}
    $entry=& wsl.exe @distribution -- cat /proc/net/tcp | Where-Object {$_ -match '0100007F:4A97\s+\S+\s+0A\s'}
    if (!$entry) {throw 'No engine listener'}
    $inode=($entry.Trim() -split '\s+')[9]
    $links=& wsl.exe @distribution -- ls -l "/proc/$EngineId/fd"
    if (!($links -match [regex]::Escape("socket:[$inode]"))) {throw 'Listener owner mismatch'}
    return ((& wsl.exe @distribution -- cat "/proc/$EngineId/stat") -split '\s+')[21]
}

function Update-IdleEngine {
    if ((Get-EngineIdentity) -ne $identity -or !(Test-EikoIdle)) {throw 'Engine changed or busy'}
    & wsl.exe @distribution -- kill -TERM "$EngineId"
    if ($LASTEXITCODE) {throw 'Could not stop idle engine'}
    for ($attempt=0; $attempt -lt 45; $attempt++) {
        Start-Sleep -Seconds 1
        & wsl.exe @distribution -- test -d "/proc/$EngineId"
        if ($LASTEXITCODE -eq 1) {break}
    }
    if ($LASTEXITCODE -ne 1) {throw 'Previous engine did not exit'}
    & $python -B -c "import launch; launch.start_engine()"
    if ($LASTEXITCODE) {throw 'Engine startup failed'}
    Write-Output 'Engine ready'
}

if ($EngineId) {
    $identity=Get-EngineIdentity
    & wsl.exe @distribution --cd "$root" -- bash ./inference.sh --check
    if ($LASTEXITCODE -or !$identity) {throw 'Engine preflight failed'}
}
if (!(Test-EikoOwner)) {throw "Gateway owner or directory changed"}
if ($CheckOnly) {Write-Output "Idle: $(Test-EikoIdle)"; exit 0}
Write-Output "Waiting for current call to end"
while ($true) {
    Start-Sleep -Seconds 2
    if (!(Get-Process -Id $GatewayId -ErrorAction SilentlyContinue)) {exit 0}
    if (!(Test-EikoIdle)) {continue}
    if ($EngineId -and (Get-EngineIdentity) -ne $identity) {throw 'Engine replaced'}
    if (!(Test-EikoOwner)) {throw "Gateway owner changed. No switch"}
    if (Test-EikoIdle) {break}
    Write-Output "New activity during preflight. Waiting again."
}
Stop-Process -Id $GatewayId
Start-Sleep -Seconds 1
if (Get-Process -Id $GatewayId -ErrorAction SilentlyContinue) {throw "Old worker still present"}
if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains 8797) {throw "Port busy"}
if ($EngineId) {
    try {Update-IdleEngine} catch {Write-Warning $_.Exception.Message}
}
$worker=Start-Process -FilePath $python -ArgumentList '-B','gateway.py' -WorkingDirectory $root -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 4
if ($worker.HasExited) {throw "New gateway exited"}
$probe=Invoke-RestMethod -Uri 'http://127.0.0.1:8797/resources' -TimeoutSec 5
if (!$probe.ram_total) {throw "Could not verify gateway"}
Write-Output "Updated and ready. PID $($worker.Id)"
