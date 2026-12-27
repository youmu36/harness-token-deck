$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($Destination).TrimEnd('\')
if ($root.Length -lt 4 -or $root -notmatch '^[A-Za-z]:\\' -or $root.Contains('..') -or $root -match '[ .]$') { throw '请选择专用的本地程序目录' }
$exe=Join-Path $root 'Harness Token Deck.exe'
$oldExe=Join-Path $root 'HarnessDeck.exe'
if (Get-Process -Name 'Harness Token Deck','HarnessDeck' -ErrorAction SilentlyContinue | Where-Object { $_.Path -in $exe,$oldExe }) { throw '请先从托盘退出程序后再试' }
function Get-DeckPath([string]$Name) {
    if (!$Name -or $Name -match '[:*?"/<>|]' -or $Name -match '(^|\\)\.\.?(\\|$)' -or [IO.Path]::IsPathRooted($Name)) { throw '文件清单无效' }
    $path=[IO.Path]::GetFullPath((Join-Path $root $Name))
    if (!$path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) { throw '文件不在程序目录' }
    $part=$path
    while ($part -and $part.Length -ge $root.Length) {
        if ((Test-Path -LiteralPath $part) -and ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '不支持链接路径' }
        $part=[IO.Path]::GetDirectoryName($part)
    }
    return $path
}
function Remove-DeckEmptyDirectories([string[]]$Names) {
    $folders=foreach($name in $Names) { [IO.Path]::GetDirectoryName((Get-DeckPath $name)) }
    foreach($path in ($folders | Sort-Object -Unique -Descending)) {
        while ($path.Length -gt $root.Length -and [IO.Directory]::Exists($path) -and ![IO.Directory]::GetFileSystemEntries($path).Length) {
            [IO.Directory]::Delete($path,$false)
            $path=[IO.Path]::GetDirectoryName($path)
        }
    }
}
function Get-DeckOwnedFiles {
    $manifest='app\installed.txt'
    $legacy=$false
    if (![IO.File]::Exists((Get-DeckPath $manifest))) {
        if (![IO.Directory]::Exists($root) -or ![IO.Directory]::GetFileSystemEntries($root).Length) { return }
        $legacy=$true
        $manifest='installed.txt'
    }
    $path=Get-DeckPath $manifest
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (![IO.File]::Exists($exe) -and ![IO.File]::Exists($oldExe))) { throw '目标非空且没有可识别的安装清单。请选择空目录或已安装的 Harness Token Deck 目录。' }
    $names=@(Get-Content -LiteralPath $path -Encoding UTF8)
    $binary=if($names -contains 'Harness Token Deck.exe'){'Harness Token Deck'}else{'HarnessDeck'}
    $entry=if($legacy){'HarnessDeck.dll'}elseif($binary -eq 'HarnessDeck'){'app\HarnessDeck.dll'}else{'app\ui\index.html'}
    if ($names -notcontains $entry -or $names -notcontains "$binary.exe") { throw '安装清单不属于此应用' }
    foreach($name in $names) {
        if ($name -match '(?i)(^|\\)(WebProfile|deck\.sqlite.*|.*\.protected(?:\..*)?|.*\.deck)(\\|$)') { throw '程序清单不能含用户数据' }
        if (!$legacy -and $name -ne "$binary.exe" -and !$name.StartsWith('app\')) { throw '程序清单路径不正确' }
        if ($legacy -and $name -notmatch '^(HarnessDeck\.exe|createdump\.exe|install\.ps1|uninstall\.ps1|README\.md|LICENSE|HarnessDeck\.(runtimeconfig|deps)\.json|[^\\]+\.(dll|xml)|[^\\]+\\.*\.(dll|css|js|html))$') { throw '旧版清单含未知文件' }
        $null=Get-DeckPath $name
        $name
    }
    $manifest
    if (!$legacy) { $null=Get-DeckPath 'Uninstall.exe'; 'Uninstall.exe' }
}
$owned=@(Get-DeckOwnedFiles)
$desktop=if($Isolated){Split-Path -Parent $root}else{[Environment]::GetFolderPath('DesktopDirectory')}
$shortcut=Join-Path $desktop 'Harness Token Deck.lnk'
$shell=New-Object -ComObject WScript.Shell
$related=[IO.File]::Exists($shortcut) -and $shell.CreateShortcut($shortcut).TargetPath -in $exe,$oldExe
