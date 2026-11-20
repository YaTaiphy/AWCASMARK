param(
    [string]$SavedGames = "",
    [switch]$NoConfig
)

$ErrorActionPreference = 'Stop'

function Find-SavedGames {
    if ($SavedGames) { return $SavedGames }
    try {
        $guid = '{4C5C32FF-BB9D-43b0-B5B4-2D72E54EAAA4}'
        $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders'
        $raw = (Get-ItemProperty -Path $key -Name $guid -ErrorAction Stop).$guid
        if ($raw) { return [Environment]::ExpandEnvironmentVariables($raw) }
    } catch { }
    return (Join-Path $env:USERPROFILE 'Saved Games')
}

$srcJester = Join-Path $PSScriptRoot 'jester'
if (-not (Test-Path $srcJester)) {
    throw "找不到 $srcJester，请在发布包的 tools 目录里运行本脚本"
}

$sg = Find-SavedGames
if (-not (Test-Path $sg)) {
    throw "保存的游戏目录不存在：$sg（可用 -SavedGames 指定）"
}

$mods = Join-Path $sg 'DCS_F4E\jester\mods'
$dstMod = Join-Path $mods 'awacsmart'
$dstInit = Join-Path $mods 'init\awacsmart'

New-Item -ItemType Directory -Force -Path $dstMod, $dstInit | Out-Null
Copy-Item (Join-Path $srcJester 'awacsmart\*') $dstMod -Recurse -Force
Copy-Item (Join-Path $srcJester 'init\awacsmart\*') $dstInit -Recurse -Force

if (-not $NoConfig) {
    $cfg = Join-Path $dstMod 'Config.lua'
    if (Test-Path $cfg) {
        $text = [IO.File]::ReadAllText($cfg, [Text.Encoding]::UTF8)
        $text = [regex]::Replace(
            $text,
            'Config\.SAVED_GAMES\s*=\s*\[\[[^\]]*\]\]',
            'Config.SAVED_GAMES = [[' + $sg + ']]')
        [IO.File]::WriteAllText($cfg, $text, (New-Object Text.UTF8Encoding($false)))
        Write-Host "已写入 Config.SAVED_GAMES = [[$sg]]"
    }
}

Write-Host "已安装：$dstMod"
Write-Host "已安装：$dstInit"
Write-Host ""
Write-Host "还差两步："
Write-Host "  1) 打开 <DCS 安装目录>\Scripts\MissionScripting.lua，注释掉 sanitizeModule('io')"
Write-Host "  2) 完全重启 DCS（不是只重开任务）"
