[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination,[switch]$Isolated,[switch]$RemoveDatabase)
. (Join-Path $PSScriptRoot 'Files.ps1')
if ($owned -notcontains 'app\installed.txt' -or $owned -notcontains 'app\deck-v2.txt') { throw '未找到本程序的安装清单' }
if ($RemoveDatabase) {
    $base=if($Isolated){Join-Path (Split-Path -Parent $root) 'test-database'}else{Join-Path $env:LOCALAPPDATA 'HarnessDeck.Local\v2'}
    function Assert-DeckDataPath([string]$Path) {
        if ($Path -notmatch '^[a-zA-Z]:\\' -or $Path -ne [IO.Path]::GetFullPath($Path) -or $Path.Length -le 3 -or $Path.Substring(3).Contains(':')) { throw '数据库路径无效' }
        if ($Isolated -and !$Path.StartsWith((Split-Path -Parent $root)+'\',[StringComparison]::OrdinalIgnoreCase)) { throw '隔离测试路径无效' }
        while ($Path -and $Path.Length -gt 3) {
            if ((Test-Path -LiteralPath $Path) -and ((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '不允许链接' }
            $Path=[IO.Path]::GetDirectoryName($Path)
        }
    }
    $pointer=Join-Path $base 'database.path'
    Assert-DeckDataPath $pointer
    $folder=if([IO.File]::Exists($pointer)){[IO.File]::ReadAllText($pointer)}else{$base}
    Assert-DeckDataPath $folder
    if (!$Isolated) {
        $trial=Join-Path $env:LOCALAPPDATA 'HarnessDeck.Local\v1'
        if ($folder -eq $trial -or $folder.StartsWith($trial+'\',[StringComparison]::OrdinalIgnoreCase)) { throw '保留旧版数据目录' }
    }
    $database=Join-Path $folder 'deck.sqlite'
    foreach ($suffix in '','-wal','-shm','-journal') { Assert-DeckDataPath ($database+$suffix) }
    $webData=Join-Path $base 'WebProfile'
    $settings=Join-Path $base 'window.json'
    Assert-DeckDataPath $settings
    Assert-DeckDataPath $webData
    $privateFiles=@()
    if ([IO.Directory]::Exists($base)) {
        $privateFiles=@(Get-ChildItem -LiteralPath $base -File -Force | Where-Object Name -Match '^(?:[0-9a-f]{32}\.protected(?:\.(?:pending|[0-9a-f]{32}))?|onedrive\.protected(?:\.new)?)$')
        foreach($file in $privateFiles){ Assert-DeckDataPath $file.FullName }
    }
    if ([IO.Directory]::Exists($webData)) {
        $profileRoot=(Resolve-Path -LiteralPath $webData).ProviderPath
        if ($profileRoot -ne ([IO.Path]::GetFullPath($base).TrimEnd('\')+'\WebProfile')) { throw '浏览器目录无效' }
        $pending=New-Object 'System.Collections.Generic.Stack[string]'
        $pending.Push($profileRoot)
        while($pending.Count) {
            foreach($entry in Get-ChildItem -LiteralPath ($pending.Pop()) -Force) {
                if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '浏览器目录含链接' }
                if ($entry.PSIsContainer) { $pending.Push($entry.FullName) }
            }
        }
    }
    if ([IO.File]::Exists($database)) {
        $locks=@()
        try {
            foreach($lockFolder in (@($base,$folder) | Select-Object -Unique)){
                $lock=Join-Path $lockFolder 'writer.lock'
                Assert-DeckDataPath $lock
                $locks+=[IO.File]::Open($lock,'Open','ReadWrite','None')
            }
            $stream=[IO.File]::Open($database,'Open','Read','None')
            try {
                $header=New-Object byte[] 64
                if ($stream.Read($header,0,64) -ne 64 -or [Text.Encoding]::ASCII.GetString($header,0,15) -ne 'SQLite format 3' -or
                    $header[60] -or $header[61] -or $header[62] -or $header[63] -notin 110,111,112,113,114,115) { throw '未识别当前应用账本' }
            } finally { $stream.Dispose() }
            foreach ($suffix in '-wal','-shm','-journal','') { [IO.File]::Delete($database+$suffix) }
            [IO.File]::Delete($pointer)
            foreach($file in $privateFiles){ [IO.File]::Delete($file.FullName) }
            [IO.File]::Delete($settings)
            if ([IO.Directory]::Exists($webData)) { Remove-Item -LiteralPath $profileRoot -Recurse -Force }
        } finally { foreach($lock in $locks){$lock.Dispose()} }
    } elseif([IO.File]::Exists($pointer)) { throw '数据库目录不可用，未删除' }
}
if (!$Isolated) {
    $run='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $startup=if(Test-Path -LiteralPath $run){ (Get-Item -LiteralPath $run).GetValue('HarnessDeck.Local.V2') }
    if ($startup -and $startup.StartsWith('"'+$exe+'" --tray --data "',[StringComparison]::OrdinalIgnoreCase)) {
        Remove-ItemProperty -LiteralPath $run -Name HarnessDeck.Local.V2
    }
}
if ($related) { Remove-Item -LiteralPath $shortcut }
foreach ($name in $owned) {
    if ($name -ne 'Uninstall.exe') { [IO.File]::Delete((Get-DeckPath $name)) }
}
Remove-DeckEmptyDirectories $owned
