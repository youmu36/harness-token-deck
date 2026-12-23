param([switch]$Long,[ValidateSet('memory','markers')][string]$Scenario)
if ($Long -and $Scenario) { throw '定向检查和长测请选择其一' }
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$dotnet = if (Test-Path .verify/sdk/dotnet.exe) { '.\.verify\sdk\dotnet.exe' } else { 'dotnet' }
& $dotnet build src/Desktop --no-restore
if ($LASTEXITCODE) {exit $LASTEXITCODE}
$extra = @()
if ($Long) { $extra += '--long' }
if ($Scenario) { $extra += "--$Scenario" }
& $dotnet 'src/Desktop/bin/Debug/net10.0-windows/win-x64/Harness Token Deck.dll' --smoke @extra
$code = $LASTEXITCODE
$dir = Get-ChildItem .verify/window-* -Directory | Where-Object Name -notlike '*-source' | Sort-Object CreationTime -Descending | Select-Object -First 1
$dir.FullName
$report = if ($code) {'failure.txt'} elseif ($Scenario -eq 'memory') {'startup.tsv'} else {'smoke.txt'}
Get-Content -LiteralPath (Join-Path $dir.FullName $report)
exit $code
