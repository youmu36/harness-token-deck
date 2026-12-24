[CmdletBinding()]
param([switch]$Offline,[switch]$Long,[switch]$Package,[string]$Group)
if ($Group -and ($Long -or $Package)) { throw '定向检查不能与长测或打包组合' }
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$version = (Get-Content -LiteralPath VERSION -Raw).Trim()
if ($version -notmatch '^(?<Number>\d+\.\d+\.\d+)(?:pre)?$' -or
    ([xml](Get-Content src/Desktop/app.manifest -Raw)).assembly.assemblyIdentity.version -ne "$($Matches.Number).0") {throw '请核对 VERSION 和 app.manifest'}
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
Invoke-CheckedProcess $dotnet @('publish','src/Desktop','-c','Release','-r','win-x64','--self-contained','true','--no-restore','-p:DebugType=None','-p:DeckLayout=true','-o',(Join-Path $payload 'app'))
Copy-Item -LiteralPath LICENSE,README.md,VERSION,THIRD_PARTY_NOTICES.md,licenses -Destination (Join-Path $payload 'app') -Recurse
[IO.File]::WriteAllText((Join-Path $payload 'app\build.txt'),$name.Substring($name.Length-15))
if (Get-ChildItem $payload -Recurse -Force | Where-Object Name -Match '^(deck\.sqlite.*|WebProfile|.*\.(log|protected|deck))$') { throw '包内存在运行数据' }
# The UI uses relative, dynamically imported chunks. Verify the entire dist tree.
$sourceUi = (Resolve-Path 'src/Web/dist').Path
foreach ($asset in Get-ChildItem -LiteralPath $sourceUi -File -Recurse) {
    $relative = [IO.Path]::GetRelativePath($sourceUi,$asset.FullName)
    $published = Get-Item -LiteralPath (Join-Path $payload 'app/ui' $relative)
    if ($asset.Length -ne $published.Length) { throw "前端资源未完整发布 $relative" }
}
$archive = Join-Path $lab "$name.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($payload,$archive)
$unpacked = Join-Path $lab 'unpacked'
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$unpacked)
& (Join-Path $PSScriptRoot 'package.ps1') -Payload $unpacked -Lab $lab -Name $name -Version $version
foreach ($folder in 'main','release') { [IO.Directory]::CreateDirectory((Join-Path $PWD $folder)) | Out-Null }
[IO.Directory]::Move($payload,(Join-Path $PWD "main/$name"))
[IO.File]::Move($archive,(Join-Path $PWD "release/$name.zip"))
[IO.File]::Move((Join-Path $lab "$name-Setup.exe"),(Join-Path $PWD "release/$name-Setup.exe"))
Write-Output "release/$name-Setup.exe 和 release/$name.zip"
