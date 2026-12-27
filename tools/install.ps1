[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination,[ValidateSet(0,1)][int]$DesktopLink=1,[switch]$Isolated)
. (Join-Path $PSScriptRoot 'Files.ps1')
$source=Join-Path $PSScriptRoot 'payload'
if (![IO.File]::Exists((Join-Path $source 'app\ui\index.html')) -or ![IO.File]::Exists((Join-Path $source 'Uninstall.exe'))) { throw '安装文件不完整' }
$incoming=@(Get-ChildItem -LiteralPath $source -File -Recurse | ForEach-Object { $_.FullName.Substring($source.Length+1) })
$incoming+='app\installed.txt'
if ($owned.Count -and $owned -notcontains 'app\deck-v2.txt') {
    throw '上一代程序请保留原目录，选择新的安装位置'
}
foreach($name in $incoming) {
    $target=Get-DeckPath $name
    if ((Test-Path -LiteralPath $target) -and $owned -notcontains $name) { throw "目标文件冲突，已保留原文件 $name" }
}
if ($DesktopLink -and [IO.File]::Exists($shortcut) -and !$related) { throw '已有同名桌面快捷方式，请取消创建快捷方式或先移走它' }
$backup=Get-DeckPath ('.upgrade-'+[guid]::NewGuid().ToString('N'))
$previous=@()
$created=@()
try {
    foreach ($name in $owned) {
        $path=Get-DeckPath $name
        if (![IO.File]::Exists($path)) { continue }
        $copy=Join-Path $backup $name
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($copy)) | Out-Null
        [IO.File]::Move($path,$copy)
        $previous+=$name
    }
    foreach ($name in $incoming) {
        $target=Get-DeckPath $name
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        if ($name -eq 'app\installed.txt') {
            $incoming | Where-Object { $_ -notin 'Uninstall.exe','app\installed.txt' } | Set-Content -LiteralPath $target -Encoding UTF8
        } else {
            [IO.File]::Copy((Join-Path $source $name),$target)
        }
        $created+=$name
    }
    if (!$Isolated -and $oldExe -ne $exe) {
        $run='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
        $startup=if(Test-Path -LiteralPath $run){ (Get-Item -LiteralPath $run).GetValue('HarnessDeck.Local.V2') }
        if ($startup -and $startup.StartsWith('"'+$oldExe+'" --tray --data "',[StringComparison]::OrdinalIgnoreCase)) {
            Set-ItemProperty -LiteralPath $run -Name HarnessDeck.Local.V2 -Value ('"'+$exe+$startup.Substring($oldExe.Length+1))
        }
    }
    if ($DesktopLink) {
        $link=$shell.CreateShortcut($shortcut)
        $link.TargetPath=$exe
        $link.WorkingDirectory=$root
        $link.Save()
    } elseif ($related) { Remove-Item -LiteralPath $shortcut }
} catch {
    foreach ($name in $created) { [IO.File]::Delete((Get-DeckPath $name)) }
    foreach ($name in $previous) { [IO.File]::Move((Join-Path $backup $name),(Get-DeckPath $name)) }
    Remove-DeckEmptyDirectories ($incoming+@($previous | ForEach-Object { [IO.Path]::GetFileName($backup)+'\'+$_ }))
    throw
}
foreach ($name in $previous) { [IO.File]::Delete((Join-Path $backup $name)) }
Remove-DeckEmptyDirectories ($previous+@($previous | ForEach-Object { [IO.Path]::GetFileName($backup)+'\'+$_ }))
