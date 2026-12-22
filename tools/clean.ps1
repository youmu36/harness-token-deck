[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateRange(0,87600)][int]$OlderThanHours=24,
    [switch]$BuildOutputs,
    [switch]$Legacy
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
if(!(Test-Path -LiteralPath (Join-Path $root 'Harness Token Deck.slnx') -PathType Leaf)){throw "找不到项目根目录 $root"}
$before=(Get-Date).AddHours(-$OlderThanHours)
$targets=@()
$verify=Join-Path $root '.verify'
if(Test-Path -LiteralPath $verify){
    if((Get-Item -LiteralPath $verify -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw $verify}
    foreach($item in Get-ChildItem -LiteralPath $verify -Force){
        if($item.PSIsContainer){
            if($item.Name -notmatch '^((case|launch|window)-[a-f0-9]{32}(-source)?|Harness( Token )?Deck(-\d+\.\d+\.\d+)?-win-x64-\d{8}-\d{6})$'){continue}
        }elseif($item.Extension -ne '.log'){continue}
        $targets+=$item.FullName
    }
}
if($BuildOutputs){
    foreach($path in 'src/Desktop/bin','src/Desktop/obj','src/Engine/bin','src/Engine/obj','tests/Checks/bin','tests/Checks/obj','src/Web/dist'){
        $targets+=Join-Path $root $path
    }
}
if($Legacy){
    $legacyPaths=@(
        'review-1221','audit-1217/Web/dist','clean-plan.txt','retention.tmp',
        'factor-fix/groups-NwP-RES0.js','factor-fix/HomeView-bbLT1oje.js','factor-fix/index-DOaRK266.js','factor-fix/KeysView-BxvlXnfJ.js'
    )
    foreach($folder in 'factor-fix','audit-1217'){
        $dir=Join-Path $verify $folder
        if(!(Test-Path -LiteralPath $dir -PathType Container)){continue}
        if((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw $dir}
        foreach($log in Get-ChildItem -LiteralPath $dir -File -Filter '*.log'){
            $legacyPaths+=Join-Path $folder $log.Name
        }
    }
    foreach($path in $legacyPaths){
        $targets+=Join-Path $verify $path
    }
}
$running=@(Get-Process | Select-Object -ExpandProperty Path -ErrorAction SilentlyContinue | Where-Object {$_ -and $_.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)})
$bytes=0L
$count=0
foreach($path in $targets){
    if(!(Test-Path -LiteralPath $path)){continue}
    $target=(Resolve-Path -LiteralPath $path).ProviderPath
    if($target -ne [IO.Path]::GetFullPath($path) -or !$target.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw $path}
    for($parent=$target;$parent -ne $root;$parent=[IO.Path]::GetDirectoryName($parent)){
        if((Get-Item -LiteralPath $parent -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw "检测到重解析点 $parent"}
    }
    $item=Get-Item -LiteralPath $target -Force
    if($item.LastWriteTime -ge $before){continue}
    if($running | Where-Object {$_.StartsWith($target+'\',[StringComparison]::OrdinalIgnoreCase)}){
        Write-Warning "跳过运行中的程序 $target"
        continue
    }
    $entries=@(if($item.PSIsContainer){Get-ChildItem -LiteralPath $target -Recurse -Force})
    if($entries | Where-Object {
        ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $_.LastWriteTime -ge $before -or
        !$_.FullName.StartsWith($target+'\',[StringComparison]::OrdinalIgnoreCase)
    } | Select-Object -First 1){
        Write-Warning "跳过链接或近期改动 $target"
        continue
    }
    if(!$PSCmdlet.ShouldProcess($target,'清理过期验证和构建产物')){continue}
    foreach($file in (@($entries | Sort-Object {$_.FullName.Length} -Descending)+$item)){
        if(!$file.PSIsContainer){$bytes+=$file.Length}
        elseif(Get-ChildItem -LiteralPath $file.FullName -Force | Select-Object -First 1){throw "目录内容发生变化 $($file.FullName)"}
        Remove-Item -LiteralPath $file.FullName -Force
    }
    $count++
}
"已清理 $count 项，共 $bytes 字节"
