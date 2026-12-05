# ============================================================================
# AWCSMARK（.NET WinForms 版）打包脚本
#
#   1) 发布程序本体（framework-dependent 单文件，需要目标机装 .NET 9 桌面运行时）
#   2) 收集 Lua 脚本 + 安装说明，压成 payload.zip 嵌入安装程序
#   3) 发布安装程序（self-contained 单文件，目标机不装 .NET 也能跑起来做检测）
#   4) 产出 dist\AWCSMARK_Setup_v<版本>.exe 和 dist\安装说明\（Lua + 使用说明）
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File .\tools\build-winforms-setup.ps1
#   powershell -ExecutionPolicy Bypass -File .\tools\build-winforms-setup.ps1 -Version 4.6.3 -SkipAppBuild
#
# 版本号：不传 -Version 时自动读 AWCSMARK.WinForms.csproj 里的 <Version>，
# 避免安装包版本和程序版本脱节（历史上出现过安装包停在 4.3.10 的情况）。
# ============================================================================

param(
    [string]$Version = "",
    [switch]$SkipAppBuild,
    [switch]$SkipSetupBuild
)

$ErrorActionPreference = 'Stop'

$root        = Split-Path -Parent $PSScriptRoot
$appProject  = Join-Path $root 'AWCSMARK.WinForms\AWCSMARK.WinForms.csproj'
$setupDir    = Join-Path $root 'installer\AWCASMARK.Setup'
$setupProject= Join-Path $setupDir 'AWCASMARK.Setup.csproj'
$luaSrc      = Join-Path $root 'tools'
$docsSrc     = Join-Path $root 'installer\安装说明'
$work        = Join-Path $root 'installer\.build'
$appOut      = Join-Path $work 'app'
$payloadRoot = Join-Path $work 'payload'
$payloadZip  = Join-Path $setupDir 'Resources\payload.zip'
$dist        = Join-Path $root 'dist'

function Write-Step([string]$text) {
    Write-Host ""
    Write-Host "==> $text" -ForegroundColor Cyan
}

function Reset-Dir([string]$path) {
    if (Test-Path $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $path | Out-Null
}

# ---------------------------------------------------------------------------
# 0. 准备
# ---------------------------------------------------------------------------
Write-Step "检查环境"
if (-not (Test-Path $appProject)) { throw "找不到 $appProject" }
if (-not (Test-Path $setupProject)) { throw "找不到 $setupProject" }

$versionMatch = Select-String -Path $appProject -Pattern 'Version>([0-9][^<]*)<' | Select-Object -First 1
if (-not $Version -and $versionMatch) { $Version = $versionMatch.Matches[0].Groups[1].Value.Trim() }
if (-not $Version) { throw "读不到 csproj 里的版本号，请用 -Version 指定" }
Write-Host ("版本: " + $Version)

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue)
if (-not $dotnet) { throw "找不到 dotnet 命令，请先安装 .NET 9 SDK" }
Write-Host ("dotnet: " + $dotnet.Source)

Reset-Dir $work
New-Item -ItemType Directory -Force -Path (Split-Path $payloadZip -Parent) | Out-Null

# ---------------------------------------------------------------------------
# 1. 发布程序本体
# ---------------------------------------------------------------------------
if (-not $SkipAppBuild) {
    Write-Step "发布 AWCSMARK 程序本体（framework-dependent 单文件）"
    dotnet publish $appProject -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:DebugType=None `
        -o $appOut
    if ($LASTEXITCODE -ne 0) { throw "程序发布失败" }
} else {
    Write-Host "（跳过程序发布，沿用上次的 $appOut）"
}

if (-not (Test-Path (Join-Path $appOut 'AWCSMARK.exe'))) {
    throw "发布目录里没有 AWCSMARK.exe：$appOut"
}

# ---------------------------------------------------------------------------
# 2. 组装 payload
# ---------------------------------------------------------------------------
Write-Step "组装安装包内容"

$appPayload = Join-Path $payloadRoot 'app'
New-Item -ItemType Directory -Force -Path $appPayload | Out-Null
Copy-Item (Join-Path $appOut '*') $appPayload -Recurse -Force
Get-ChildItem $appPayload -Filter '*.pdb' -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

# Lua：DCS 钩子
$luaDst = Join-Path $payloadRoot 'lua'
New-Item -ItemType Directory -Force -Path $luaDst | Out-Null
Copy-Item (Join-Path $luaSrc 'dcs_hook\awacs_hook.lua') $luaDst -Force
Copy-Item (Join-Path $luaSrc 'dcs_hook\AWCSMARK.lua')  $luaDst -Force
Copy-Item (Join-Path $luaSrc 'dcs_hook\MilSightExport.lua') $luaDst -Force

# Lua：F-4E 杰哥 mod
$jesterDst = Join-Path $luaDst 'jester\awacsmart'
$jesterInit = Join-Path $luaDst 'jester\init\awacsmart'
New-Item -ItemType Directory -Force -Path $jesterDst, $jesterInit | Out-Null
Copy-Item (Join-Path $luaSrc 'jester\awacsmart\*.lua') $jesterDst -Force
Copy-Item (Join-Path $luaSrc 'jester\init\awacsmart\*.lua') $jesterInit -Force

# 安装目录里的说明（docs → 安装后改名“说明”）
$docsPayload = Join-Path $payloadRoot 'docs'
New-Item -ItemType Directory -Force -Path $docsPayload | Out-Null
Copy-Item (Join-Path $docsSrc '安装说明.html') $docsPayload -Force
if (Test-Path (Join-Path $docsSrc '操作说明-v4.10.html')) {
    Copy-Item (Join-Path $docsSrc '操作说明-v4.10.html') $docsPayload -Force
}

Write-Step "压缩 payload.zip"
if (Test-Path $payloadZip) { Remove-Item -LiteralPath $payloadZip -Force }
Compress-Archive -Path (Join-Path $payloadRoot '*') -DestinationPath $payloadZip -CompressionLevel Optimal
Write-Host ("payload.zip = " + [math]::Round((Get-Item $payloadZip).Length / 1MB, 2) + " MB")

# ---------------------------------------------------------------------------
# 3. 发布安装程序（self-contained：没 .NET 的机器也能弹出检测窗口）
# ---------------------------------------------------------------------------
if (-not $SkipSetupBuild) {
    Write-Step "发布安装程序（self-contained 单文件）"
    $setupOut = Join-Path $work 'setup'
    dotnet publish $setupProject -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:Version=$Version `
        -o $setupOut
    if ($LASTEXITCODE -ne 0) { throw "安装程序发布失败" }
} else {
    $setupOut = Join-Path $work 'setup'
    Write-Host "（跳过安装程序发布，沿用上次的 $setupOut）"
}

# ---------------------------------------------------------------------------
# 4. 产出 dist
# ---------------------------------------------------------------------------
Write-Step "生成 dist\"
New-Item -ItemType Directory -Force -Path $dist | Out-Null

$setupExe = Join-Path $setupOut 'AWCSMARK_Setup.exe'
if (-not (Test-Path $setupExe)) { throw "找不到安装程序：$setupExe" }
$distExe = Join-Path $dist ("AWCSMARK_Setup_v" + $Version + ".exe")
Copy-Item $setupExe $distExe -Force

# 安装说明文件夹：使用说明 + 可直接手工复制的 Lua
$distDocs = Join-Path $dist '安装说明'
Reset-Dir $distDocs
Copy-Item (Join-Path $docsSrc '安装说明.html') $distDocs -Force
if (Test-Path (Join-Path $docsSrc '操作说明-v4.10.html')) {
    Copy-Item (Join-Path $docsSrc '操作说明-v4.10.html') $distDocs -Force
}
$distLua = Join-Path $distDocs 'lua'
$distJester = Join-Path $distLua 'jester\awacsmart'
$distJesterInit = Join-Path $distLua 'jester\init\awacsmart'
New-Item -ItemType Directory -Force -Path $distLua, $distJester, $distJesterInit | Out-Null
Copy-Item (Join-Path $luaSrc 'dcs_hook\awacs_hook.lua') $distLua -Force
Copy-Item (Join-Path $luaSrc 'dcs_hook\AWCSMARK.lua')  $distLua -Force
Copy-Item (Join-Path $luaSrc 'dcs_hook\MilSightExport.lua') $distLua -Force
Copy-Item (Join-Path $luaSrc 'jester\awacsmart\*.lua') $distJester -Force
Copy-Item (Join-Path $luaSrc 'jester\init\awacsmart\*.lua') $distJesterInit -Force

# ---------------------------------------------------------------------------
# 5. 汇总
# ---------------------------------------------------------------------------
Write-Step "完成"
Write-Host ("安装程序： " + $distExe + "  (" + [math]::Round((Get-Item $distExe).Length / 1MB, 1) + " MB)")
Write-Host ("安装说明： " + $distDocs)
Write-Host ""
Write-Host "验证安装（不会动真实的保存的游戏）："
Write-Host ("  " + $distExe + ' --probe="%TEMP%\awc_probe.txt"')
Write-Host ("  " + $distExe + ' --silent --dir="%TEMP%\awc_test" --saved-games="%TEMP%\awc_sg" --no-shortcut --no-jester')

