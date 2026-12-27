[CmdletBinding()]
param([switch]$Offline,[switch]$Long,[switch]$Package,[string]$Group)
if ($Group -and ($Long -or $Package)) { throw '定向检查不能与长测或打包组合' }
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$version = (Get-Content -LiteralPath VERSION -Raw).Trim()
if ($version -notmatch '^(?<Number>\d+\.\d+\.\d+(?:\.\d+)?)(?:pre)?$') {throw '请核对 VERSION'}
$fileVersion = $Matches.Number
if (([version]$fileVersion).Revision -lt 0) { $fileVersion += '.0' }
if (([xml](Get-Content src/Desktop/app.manifest -Raw)).assembly.assemblyIdentity.version -ne $fileVersion) {throw '请核对 VERSION 和 app.manifest'}
$dotnet = if (Test-Path .verify/sdk/dotnet.exe) { '.\.verify\sdk\dotnet.exe' } else { 'dotnet' }
function Invoke-CheckedProcess {
    param([string]$Program,[string[]]$Arguments)
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program $Arguments 退出码 $LASTEXITCODE" }
}
$restore = @()
if ($Offline) { $restore = @('--source',"$HOME/.nuget/packages",'-p:NuGetAudit=false') }
if ($Group) {
    Invoke-CheckedProcess $dotnet (@('restore','tests/Checks') + $restore)
    Invoke-CheckedProcess $dotnet @('run','--project','tests/Checks','--no-restore','--','--group',$Group)
    return
}
if (!(Test-Path src/Web/node_modules) -or !$Offline) {
    $npmArgs = @('--prefix','src/Web','ci','--no-fund','--no-audit')
    if ($Offline) { $npmArgs += '--offline' }
    Invoke-CheckedProcess npm.cmd $npmArgs
}
Invoke-CheckedProcess npm.cmd @('--prefix','src/Web','run','build')
Invoke-CheckedProcess $dotnet (@('restore','Harness Token Deck.slnx') + $restore)
Invoke-CheckedProcess $dotnet @('build','Harness Token Deck.slnx','--no-restore')
Invoke-CheckedProcess $dotnet @('run','--project','tests/Checks','--no-build','--no-restore')
$smoke = @('-NoProfile','-File','tools/smoke.ps1')
if ($Long) { $smoke += '-Long' }
Invoke-CheckedProcess pwsh $smoke
Invoke-CheckedProcess python @('-X','utf8','tools/lint-docs.py')
if (!$Package) { return }
Invoke-CheckedProcess $dotnet (@('restore','src/Desktop','-r','win-x64','-p:SelfContained=true') + $restore)
$name = "Harness Token Deck-$version-win-x64-" + (Get-Date -Format yyyyMMdd-HHmmss)
$lab = Join-Path $PWD ".verify/$name"
$payload = Join-Path $lab 'package'
if (Test-Path -LiteralPath $lab) { throw '临时目录已存在' }
function Publish-DeckEdition([string]$Folder,[bool]$Installed) {
    Invoke-CheckedProcess $dotnet @('publish','src/Desktop','-c','Release','-r','win-x64','--self-contained','true','--no-restore','-p:DebugType=None','-p:DeckLayout=true',"-p:DeckInstalled=$Installed",'-o',(Join-Path $Folder 'app'))
    Copy-Item -LiteralPath LICENSE,README.md,VERSION,THIRD_PARTY_NOTICES.md,licenses -Destination (Join-Path $Folder 'app') -Recurse
    [IO.File]::WriteAllText((Join-Path $Folder 'app\build.txt'),$name.Substring($name.Length-15))
    [IO.File]::WriteAllText((Join-Path $Folder 'app\deck-v2.txt'),'HarnessDeck.Local.V2')
    if (Get-ChildItem $Folder -Recurse -Force | Where-Object Name -Match '^(deck\.sqlite.*|WebProfile|.*\.(log|protected(?:\..*)?|deck))$') { throw '包内存在运行数据' }
}
Publish-DeckEdition $payload $true
# The UI uses relative, dynamically imported chunks. Verify the entire dist tree.
$sourceUi = (Resolve-Path 'src/Web/dist').Path
foreach ($asset in Get-ChildItem -LiteralPath $sourceUi -File -Recurse) {
    $relative = [IO.Path]::GetRelativePath($sourceUi,$asset.FullName)
    $published = Get-Item -LiteralPath (Join-Path $payload 'app/ui' $relative)
    if ($asset.Length -ne $published.Length) { throw "前端资源未完整发布 $relative" }
}
& (Join-Path $PSScriptRoot 'package.ps1') -Payload $payload -Lab $lab -Name $name -Version $version
# The local launcher selects its own data root even when moved or renamed.
foreach ($folder in 'main','release') { [IO.Directory]::CreateDirectory((Join-Path $PWD $folder)) | Out-Null }
$trialFolder=Join-Path $PWD "main/$name"
if (Test-Path -LiteralPath $trialFolder) { throw '本地试用目录已存在' }
Publish-DeckEdition $trialFolder $false
$trial=Start-Process -FilePath (Join-Path $trialFolder 'Harness Token Deck.exe') -ArgumentList '--verify-start --verify-trial' -PassThru -WindowStyle Hidden
if (!$trial.WaitForExit(90000)) { $trial.Kill();throw '本地试用版启动超时' }
if ($trial.ExitCode) {throw "本地试用版或数据目录隔离检查失败 $($trial.ExitCode)"}
[IO.File]::Move((Join-Path $lab "$name-Setup.exe"),(Join-Path $PWD "release/$name-Setup.exe"))
Write-Output "release/$name-Setup.exe 和 main/$name/Harness Token Deck.exe"
