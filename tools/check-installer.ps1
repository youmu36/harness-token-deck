# Exercise the data boundary without installing the application or touching startup settings.
$ErrorActionPreference='Stop'
$lab=Join-Path (Split-Path $PSScriptRoot) ('.verify/installer-check-'+[guid]::NewGuid().ToString('N'))
$helpers=New-Item -ItemType Directory -Path (Join-Path $lab 'helpers')
foreach ($script in 'install.ps1','uninstall.ps1','installer/Files.ps1') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination $helpers.FullName
}
$payload=Join-Path $helpers.FullName 'payload'
$current=Join-Path $lab 'current'
$trial=Join-Path $lab 'trial'
$data=Join-Path $lab 'test-database'
$external=Join-Path $lab 'moved'
foreach ($folder in (Join-Path $payload 'app/ui'),$data,$external,$trial) {
    [IO.Directory]::CreateDirectory($folder) | Out-Null
}
function Write-DeckFixture([string]$Folder,[string[]]$Files) {
    foreach ($name in $Files) { [IO.File]::WriteAllText((Join-Path $Folder $name),'synthetic') }
}
function Install-DeckFixture([string]$Folder) {
    & (Join-Path $helpers.FullName 'install.ps1') -Isolated -Destination $Folder -DesktopLink 0
}
function Uninstall-DeckFixture([switch]$Clear) {
    & (Join-Path $helpers.FullName 'uninstall.ps1') -Isolated -Destination $current -RemoveDatabase:$Clear
}
Write-DeckFixture $payload @('Harness Token Deck.exe','Uninstall.exe','app/deck-v2.txt','app/ui/index.html')
Write-DeckFixture $trial @('HarnessDeck.exe','HarnessDeck.dll')
@('HarnessDeck.exe','HarnessDeck.dll') | Set-Content -LiteralPath (Join-Path $trial 'installed.txt')
$blocked=$false
try { Install-DeckFixture $trial } catch { $blocked=$_.Exception.Message.Contains('上一代程序') }
if (!$blocked -or !(Test-Path -LiteralPath (Join-Path $trial 'HarnessDeck.dll'))) { throw 'trial folder was modified' }
Install-DeckFixture $current
Install-DeckFixture $current
$privateFiles=@('12345678123456781234567812345678.protected','12345678123456781234567812345678.protected.pending',
    'onedrive.protected','onedrive.protected.new','window.json')
Write-DeckFixture $data ($privateFiles+@('writer.lock','other.protected','backup.deck'))
Write-DeckFixture $external @('writer.lock','neighbor.txt')
[IO.File]::WriteAllText((Join-Path $data 'database.path'),$external)
$database=Join-Path $external 'deck.sqlite'
$header=New-Object byte[] 100
[Text.Encoding]::ASCII.GetBytes('SQLite format 3').CopyTo($header,0)
$header[63]=109
[IO.File]::WriteAllBytes($database,$header)
$blocked=$false
try { Uninstall-DeckFixture -Clear } catch { $blocked=$_.Exception.Message.Contains('未识别当前应用账本') }
if (!$blocked -or !(Test-Path -LiteralPath $database)) { throw 'trial data was not protected' }
$header[63]=112
[IO.File]::WriteAllBytes($database,$header)
Uninstall-DeckFixture
foreach($name in $privateFiles) {if (!(Test-Path -LiteralPath (Join-Path $data $name))) {throw 'default removal cleared private data'}}
if (!(Test-Path -LiteralPath $database)) {throw 'default removal cleared database'}
# NSIS removes its own file. Install the next fixture in a separate folder.
$current=Join-Path $lab 'replacement'
Install-DeckFixture $current
Uninstall-DeckFixture -Clear
foreach($name in $privateFiles) {if (Test-Path -LiteralPath (Join-Path $data $name)) {throw 'private file left behind'}}
if ((Test-Path -LiteralPath $database) -or !(Test-Path -LiteralPath (Join-Path $external 'neighbor.txt')) -or
    !(Test-Path -LiteralPath (Join-Path $data 'other.protected')) -or !(Test-Path -LiteralPath (Join-Path $data 'backup.deck'))) {
    throw 'unexpected file removal boundary'
}
Write-Output 'OK: isolated install, same-generation upgrade, trial refusal, optional data removal and private file boundaries'
