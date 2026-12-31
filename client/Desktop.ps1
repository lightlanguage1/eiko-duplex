# Build or open the native client without assuming a drive, IDE or research installation.
param([ValidateSet('Open','Build','Path','Update')][string]$Action='Open')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$localPath=Join-Path $root '.eiko.local.json'
$map=$env:EIKO_RESEARCH_MAP
if (!$map -and (Test-Path -LiteralPath $localPath)) {
    $map=(Get-Content -LiteralPath $localPath -Raw -Encoding UTF8 | ConvertFrom-Json).researchMap
}
if (!$map) { $map='research_map' }
if (![IO.Path]::IsPathRooted($map)) { $map=Join-Path $root $map }
$project=Split-Path ([IO.Path]::GetFullPath($map).TrimEnd('\')) -Parent
$integrated=Test-Path -LiteralPath (Join-Path $project 'configs\eiko.json') -PathType Leaf
if (!$integrated) { $project=$root }
$desktop=Join-Path $project 'EIKO.exe'
if ($Action -eq 'Path') { return $desktop }
if ($Action -ne 'Open' -or !(Test-Path -LiteralPath $desktop -PathType Leaf)) {
    if ($integrated) {
        & (Join-Path $project 'configs\publish-eiko.ps1') | Out-Host
    } else {
        $output=Join-Path $PSScriptRoot 'bin\desktop'
        $projectFile=Join-Path $PSScriptRoot 'EIKO.csproj'
        if (!$env:EIKO_PYTHON -and (Test-Path -LiteralPath "$root\.venv\Scripts\python.exe")) {
            $env:EIKO_PYTHON=Join-Path $root '.venv\Scripts\python.exe'
        }
        & dotnet publish $projectFile -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:NuGetAudit=false -o $output
        if ($LASTEXITCODE) {throw 'EIKO desktop build failed. Check .NET 10 SDK, Python and Cale download access.'}
        Move-Item -LiteralPath (Join-Path $output 'EIKO.Native.exe') -Destination $desktop -Force
    }
}
if ($Action -ne 'Build') {
    Start-Process -FilePath $desktop -WorkingDirectory $project -ArgumentList '--home'
}
