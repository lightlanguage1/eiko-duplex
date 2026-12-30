# Prebuild the bounded private desktop UIA reader with the installed .NET Framework.
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$references = 'WPF\UIAutomationClient.dll','WPF\UIAutomationTypes.dll','WPF\WindowsBase.dll','System.Web.Extensions.dll'
$arguments = foreach ($reference in $references) { '/reference:' + (Join-Path $framework $reference) }
& (Join-Path $framework 'csc.exe') /nologo /optimize+ /target:exe "/out:$PSScriptRoot\private_uia.exe" @arguments "$PSScriptRoot\private_uia.cs"
if ($LASTEXITCODE -ne 0) { throw 'Private UIA helper compilation failed.' }
