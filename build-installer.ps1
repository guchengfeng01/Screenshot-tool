param(
    # Framework：框架依赖版，安装包小（需要系统已装 .NET 8 桌面运行时）
    # SelfContained：自包含版，装了就能跑，体积大
    # Both：两个都出
    [ValidateSet("Framework", "SelfContained", "Both")]
    [string]$Mode = "Framework",

    # 跳过 dotnet publish，直接用 dist\framework / dist\selfcontained 里已有的产物打包
    [switch]$SkipPublish,

    # 不传则依次探测：用户目录、Program Files (x86)、Program Files
    [string]$InnoSetup = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csproj = Join-Path $root "src\WeChatSnip\WeChatSnip.csproj"

if ([string]::IsNullOrWhiteSpace($InnoSetup)) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 7\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 7\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
    )

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            $InnoSetup = $candidate
            break
        }
    }

    if ([string]::IsNullOrWhiteSpace($InnoSetup)) {
        $InnoSetup = $candidates[0]
    }
}

# 版本号唯一来源：csproj 里的 <Version>。设置窗口、托盘、安装包都跟着它走。
[xml]$project = Get-Content -LiteralPath $csproj
$version = ($project.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Version not found in csproj."
}

# 优先用系统安装的 .NET SDK；仓库不再自带 700 MB 的 SDK，
# .tools\dotnet 里如果有（手动恢复过），当作兜底。
$dotnetLocal = Join-Path $root ".tools\dotnet\dotnet.exe"
if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    $dotnet = "dotnet"
}
elseif (Test-Path -LiteralPath $dotnetLocal) {
    $dotnet = $dotnetLocal
}
else {
    throw "找不到 dotnet。请安装 .NET 8 SDK（winget install Microsoft.DotNet.SDK.8），或运行 .tools\dotnet-install.ps1 -InstallDir .tools\dotnet 恢复仓库自带的 SDK。"
}

function Publish-App {
    param(
        [string]$OutDir,
        [bool]$SelfContained
    )

    if (Test-Path -LiteralPath $OutDir) {
        # 少数环境会拦截删除（文件被占用、回收站策略），这时直接让 publish 覆盖同名文件即可，
        # 不值得为"清空目录"把整个打包流程卡死。
        try {
            Remove-Item -LiteralPath $OutDir -Recurse -Force -Confirm:$false -ErrorAction Stop
        }
        catch {
            Write-Warning "无法清空 $OutDir（$($_.Exception.Message)），改为覆盖发布。"
        }
    }

    $publishArgs = @(
        "publish", $csproj,
        "-c", "Release",
        "-r", "win-x64",
        "--self-contained", $(if ($SelfContained) { "true" } else { "false" }),
        "-p:PublishSingleFile=true",
        "-p:DebugType=none",
        "-p:DebugSymbols=false",
        "-o", $OutDir,
        "-nologo", "-v", "q"
    )

    # 单文件压缩只有自包含模式支持，框架依赖下打开会报 NETSDK1176。
    if ($SelfContained) {
        $publishArgs += "-p:IncludeNativeLibrariesForSelfExtract=true"
        $publishArgs += "-p:EnableCompressionInSingleFile=true"
    }

    $kind = if ($SelfContained) { "self-contained" } else { "framework-dependent" }
    Write-Output "Publishing ($kind) -> $OutDir"

    & $dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }
}

# 安装包里放纯文本说明（记事本直接能看），由 README.md 转出来，避免两份内容各写各的。
function Write-ReadmeTxt {
    $readmeMd = Join-Path $root "README.md"
    $readmeTxt = Join-Path $root "dist\README.txt"
    if (-not (Test-Path -LiteralPath $readmeMd)) {
        throw "Missing $readmeMd."
    }

    $text = Get-Content -LiteralPath $readmeMd -Raw -Encoding UTF8
    $tick = [char]96                                                               # 反引号，避免脚本源码里出现连续反引号
    $text = [regex]::Replace($text, '(?m)^!\[[^\]]*\]\([^)]*\)\s*$', '')         # 整行图片
    $text = [regex]::Replace($text, '!\[[^\]]*\]\([^)]*\)', '')                   # 行内图片
    $text = [regex]::Replace($text, '\[([^\]]+)\]\(([^)]+)\)', '$1（$2）')        # 链接
    $text = [regex]::Replace($text, ('(?m)^\s*' + $tick + '{3}.*$'), '')          # 代码围栏
    $text = [regex]::Replace($text, ($tick + '([^' + $tick + ']*)' + $tick), '$1') # 行内代码
    $text = [regex]::Replace($text, '(?m)^#{1,6}\s*', '')                         # 标题井号
    $text = [regex]::Replace($text, '\*\*([^*]+)\*\*', '$1')                      # 粗体
    $text = [regex]::Replace($text, '(?m)^\s*-{3,}\s*$', ('-' * 60))              # 分隔线
    $text = [regex]::Replace($text, '(\r?\n){3,}', "`r`n`r`n")                     # 连续空行
    $text = $text.Trim() + "`r`n"

    # 带 BOM 的 UTF-8：老版记事本也能正确识别中文。
    [System.IO.File]::WriteAllText($readmeTxt, $text, (New-Object System.Text.UTF8Encoding($true)))
}

function Build-Installer {
    param(
        [string]$SourceDir,
        [bool]$SelfContainedPackage
    )

    $isccArgs = @("/DMyAppVersion=$version", "/DSourceDir=$SourceDir")
    if ($SelfContainedPackage) {
        $isccArgs += "/DFullPackage"
    }

    Write-Output "Compiling installer from $SourceDir"
    & $InnoSetup @isccArgs (Join-Path $root "installer\WeChatSnip.iss")
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup failed with exit code $LASTEXITCODE"
    }
}

if (-not (Test-Path -LiteralPath $InnoSetup)) {
    throw "Inno Setup compiler not found: $InnoSetup"
}

$frameworkDir = Join-Path $root "dist\framework"
$selfContainedDir = Join-Path $root "dist\selfcontained"

Write-ReadmeTxt

$buildFramework = $Mode -eq "Framework" -or $Mode -eq "Both"
$buildSelfContained = $Mode -eq "SelfContained" -or $Mode -eq "Both"

if (-not $SkipPublish) {
    if ($buildFramework) { Publish-App -OutDir $frameworkDir -SelfContained $false }
    if ($buildSelfContained) { Publish-App -OutDir $selfContainedDir -SelfContained $true }
}

Write-Output "Version: $version"

if ($buildFramework) {
    Build-Installer -SourceDir $frameworkDir -SelfContainedPackage $false
}

if ($buildSelfContained) {
    Build-Installer -SourceDir $selfContainedDir -SelfContainedPackage $true
}

$results = @()
if ($buildFramework) {
    $results += Join-Path $root "dist\WeChatSnip-Setup-$version.exe"
}
if ($buildSelfContained) {
    $results += Join-Path $root "dist\WeChatSnip-Setup-$version-full.exe"
}

foreach ($setup in $results) {
    if (-not (Test-Path -LiteralPath $setup)) {
        throw "Installer was not generated: $setup"
    }

    Write-Output ("Installer: {0}" -f $setup)
    Write-Output ("Size: {0:N1} MB" -f ((Get-Item -LiteralPath $setup).Length / 1MB))
}
