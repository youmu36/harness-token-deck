[CmdletBinding()]
param([Parameter(Mandatory)][string]$Payload,[Parameter(Mandatory)][string]$Lab,[Parameter(Mandatory)][string]$Name,[Parameter(Mandatory)][string]$Version)
$ErrorActionPreference='Stop'
$compiler=@($env:HTD_MAKENSIS,(Get-Command makensis.exe -ErrorAction SilentlyContinue).Source,
    (Join-Path $PWD ".verify/compiler/makensis.exe"),
    "$env:LOCALAPPDATA\tauri\NSIS\makensis.exe","${env:ProgramFiles(x86)}\NSIS\makensis.exe","$env:ProgramFiles\NSIS\makensis.exe") |
    Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
if (!$compiler) { throw '需要 NSIS 3，或设置 HTD_MAKENSIS 指向 makensis.exe' }
$helpers=New-Item -ItemType Directory -Path (Join-Path $Lab 'helpers')
foreach ($script in 'install.ps1','uninstall.ps1','installer/Files.ps1') {
    Get-Content -LiteralPath (Join-Path $PSScriptRoot $script) -Raw -Encoding UTF8 |
        Set-Content -LiteralPath (Join-Path $helpers.FullName (Split-Path -Leaf $script)) -Encoding utf8BOM
}
$setup=Join-Path $Lab "$Name-Setup.exe"
$kbytes=[math]::Ceiling((Get-ChildItem -LiteralPath $Payload -Recurse -File | Measure-Object -Property Length -Sum).Sum/1024)
$fileVersion=$Version -replace 'pre$'
if (([version]$fileVersion).Revision -lt 0) { $fileVersion += '.0' }
& $compiler /V2 /INPUTCHARSET UTF8 "/DAPPVERSION=$Version" "/DFILEVERSION=$fileVersion" "/DKBYTES=$kbytes" "/DOUTPUT=$setup" "/DHELPERS=$($helpers.FullName)" "/DPAYLOAD=$Payload" "/DBUILD=$($Name.Substring($Name.Length-15))" (Join-Path $PSScriptRoot 'installer\Setup.nsi')
if ($LASTEXITCODE -ne 0) { throw '安装向导生成失败' }
function Invoke-DeckTest([string]$File,[string]$Options,[int]$Expected=0) {
    if ((Split-Path -Leaf $File) -eq 'Uninstall.exe') {
        # NSIS runs the uninstaller in a temporary child process.
        $job=Start-Process -FilePath $File -ArgumentList $Options -WindowStyle Hidden -PassThru -Wait
    } else {
        $job=Start-Process -FilePath $File -ArgumentList $Options -WindowStyle Hidden -PassThru
        if (!$job.WaitForExit(90000)) { $job.Kill();throw "超时 $File" }
    }
    if ($job.ExitCode -ne $Expected) { throw "$File $Options 退出码 $($job.ExitCode)" }
}
$target=Join-Path $Lab '自定义 安装目录'
$link=Join-Path $Lab 'Harness Token Deck.lnk'
$exe=Join-Path $target 'Harness Token Deck.exe'
$uninstaller=Join-Path $target 'Uninstall.exe'
$neighbor=Join-Path $Lab 'other-app'
[IO.Directory]::CreateDirectory($neighbor) | Out-Null
Set-Content -LiteralPath (Join-Path $neighbor 'prefs') -Value 'preserve'
Invoke-DeckTest $setup "/S /ISOLATED /D=$neighbor" 3
if ((Get-ChildItem -LiteralPath $neighbor).Count -ne 1) { throw '非空目录保护失败' }
Invoke-DeckTest $setup "/S /ISOLATED /D=$target"
foreach($binary in $setup,$exe,$uninstaller){
    if ((Get-Item -LiteralPath $binary).VersionInfo.ProductVersion -ne $Version) { throw "产品版本不匹配 $binary" }
}
if (!(Test-Path -LiteralPath $uninstaller) -or ((New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath -ne $exe)) { throw '快捷方式或卸载程序缺失' }
if (((Get-ChildItem -LiteralPath $target -Name | Sort-Object) -join ',') -ne 'app,Harness Token Deck.exe,Uninstall.exe') { throw '安装目录不整洁' }
Invoke-DeckTest $exe '--verify-start --verify-installed'
Set-Content -LiteralPath (Join-Path $target 'my-notes.txt') -Value 'keep'
$stamp=Join-Path $target 'app\build.txt'
$build=$Name.Substring($Name.Length-15)
if ([IO.File]::ReadAllText($stamp) -ne $build) {throw '版本未写入'}
[IO.File]::WriteAllText($stamp,'99991231-235959')
Invoke-DeckTest $setup "/S /ISOLATED /D=$target" 2
if ([IO.File]::ReadAllText($stamp) -ne '99991231-235959') {throw '静默降级未拦截'}
[IO.File]::WriteAllText($stamp,'20200101-000000')
$obsolete=Join-Path $target 'app\retired.dll'
Set-Content -LiteralPath $obsolete -Value 'obsolete'
Add-Content -LiteralPath (Join-Path $target 'app\installed.txt') -Value 'app\retired.dll' -Encoding utf8
Invoke-DeckTest $setup "/S /ISOLATED /D=$target"
if ([IO.File]::ReadAllText($stamp) -ne $build -or (Test-Path -LiteralPath $obsolete)) {throw '清单差异升级失败'}
Invoke-DeckTest $setup "/S /ISOLATED /NODESKTOP /D=$target"
if (Test-Path -LiteralPath $link) { throw '已取消的快捷方式仍存在' }
Invoke-DeckTest $exe '--verify-start --verify-installed'
$dataRoot=Join-Path $Lab 'test-database'
$custom=Join-Path $Lab '独立 账本'
foreach($folder in $dataRoot,$custom){
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    [IO.File]::WriteAllText((Join-Path $folder 'writer.lock'),'')
}
[IO.File]::WriteAllText((Join-Path $dataRoot 'database.path'),$custom)
$database=Join-Path $custom 'deck.sqlite'
$sample=Get-ChildItem -LiteralPath (Join-Path $PWD '.verify') -Directory -Filter 'window-*' | Where-Object {Test-Path -LiteralPath (Join-Path $_.FullName 'smoke.txt')} | Sort-Object CreationTime -Descending | Select-Object -First 1
Copy-Item -LiteralPath (Join-Path $sample.FullName 'deck.sqlite') -Destination $database
Set-Content -LiteralPath (Join-Path $custom '保留.deck') -Value 'backup'
$protected=Join-Path $dataRoot '12345678123456781234567812345678.protected'
$privateFixtures=@('onedrive.protected','onedrive.protected.new','12345678123456781234567812345678.protected.pending')
foreach($file in $privateFixtures){[IO.File]::WriteAllText((Join-Path $dataRoot $file),'fixture')}
$webData=Join-Path $dataRoot 'WebProfile'
[IO.Directory]::CreateDirectory($webData) | Out-Null
[IO.File]::WriteAllText((Join-Path $webData 'mock'),'fixture')
[IO.File]::WriteAllText($protected,'fixture')
[IO.File]::WriteAllText((Join-Path $dataRoot 'window.json'),'{}')
[IO.File]::WriteAllText((Join-Path $dataRoot 'neighbor.txt'),'keep')
Invoke-DeckTest $uninstaller "/S /ISOLATED"
foreach($file in $privateFixtures){if (!(Test-Path -LiteralPath (Join-Path $dataRoot $file))){throw '默认卸载不应删除授权文件'}}
if (!(Test-Path -LiteralPath $database) -or !(Test-Path -LiteralPath $webData) -or !(Test-Path -LiteralPath $protected)) {throw '默认卸载没有保留数据库和设置'}
if (((Get-ChildItem -LiteralPath $target -Name) -join ',') -ne 'my-notes.txt' -or (Get-Content -LiteralPath (Join-Path $target 'my-notes.txt')) -ne 'keep') { throw '卸载应仅保留用户文件' }
# Simulate the flat install manifest written by the previous trial.
$legacy=Join-Path $Lab 'HarnessDeck.Local.V1'
[IO.Directory]::CreateDirectory($legacy) | Out-Null
$oldFiles='HarnessDeck.exe','HarnessDeck.dll','Engine.dll','install.ps1','uninstall.ps1'
foreach($file in $oldFiles){ Set-Content -LiteralPath (Join-Path $legacy $file) -Value 'previous' }
$oldFiles | Set-Content -LiteralPath (Join-Path $legacy 'installed.txt')
Invoke-DeckTest $setup "/S /ISOLATED /D=$legacy" 3
if (!(Test-Path -LiteralPath (Join-Path $legacy 'Engine.dll')) -or (Test-Path -LiteralPath (Join-Path $legacy 'app\ui\index.html'))) { throw '旧版目录保护失败' }
$fresh=Join-Path $Lab 'HarnessDeck.Local.V2'
Invoke-DeckTest $setup "/S /ISOLATED /D=$fresh"
Invoke-DeckTest (Join-Path $fresh 'Uninstall.exe') "/S /ISOLATED /REMOVEDATABASE"
foreach($file in $privateFixtures){if (Test-Path -LiteralPath (Join-Path $dataRoot $file)){throw '未按选择清理授权文件'}}
if ((Test-Path -LiteralPath $webData) -or (Test-Path -LiteralPath $protected) -or (Test-Path -LiteralPath (Join-Path $dataRoot 'window.json')) -or !(Test-Path -LiteralPath (Join-Path $dataRoot 'neighbor.txt'))) {throw '授权或本机配置清理边界错误'}
if ((Test-Path -LiteralPath $database) -or (Test-Path -LiteralPath (Join-Path $dataRoot 'database.path')) -or !(Test-Path -LiteralPath (Join-Path $custom '保留.deck'))) {throw '自定义账本清理或邻接文件保护失败'}
if ((Test-Path -LiteralPath $fresh) -or (Test-Path -LiteralPath $link) -or (Get-Content -LiteralPath (Join-Path $neighbor 'prefs')) -ne 'preserve') { throw '卸载验证失败' }
Write-Output '通过自定义目录、空目录保护、快捷方式、覆盖升级、启动、卸载与旧目录保护。'
