#requires -Version 7.2
# 在单独目录中打包并从解压后的源代码构建。全过程不依赖 Git 和本机的 Codex 会话。
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Build on Windows with the .NET 10 SDK.' }
$root = Split-Path -Parent $PSScriptRoot
$project = 'src/CodexPulse/CodexPulse.csproj'
$properties = ([xml](Get-Content -LiteralPath (Join-Path $root $project) -Raw)).Project.PropertyGroup
$version = $properties.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part release version.' }
$name = "CodexPulse-$version"
$rid = 'win-x64'
$work = Join-Path $root ("artifacts/release-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$source = Join-Path $work "$name-source"
$bundle = Join-Path $work "$name-$rid"
$dist = Join-Path $work 'dist'
$licenses = Join-Path $bundle 'licenses'
[void][IO.Directory]::CreateDirectory($dist)
[void][IO.Directory]::CreateDirectory($licenses)

# 明确列出可公开文件。新源文件需要同步加入列表，避免误发临时文件或悄悄漏编译。
$files = @(
    '.gitattributes', '.gitignore', '.github/workflows/ci.yml', 'scripts/package.ps1'
    'CodexPulse.sln', 'global.json', 'LICENSE', 'README.md', 'README.en.md'
    'assets/welcome.png', 'assets/overview.png', 'assets/calls.png'
    'assets/steps-dark.png', 'assets/summary.png', 'assets/usage-demo.png'
    'assets/pulse.svg', 'assets/demo-day.gif', 'assets/demo-night.gif'
)
$code = @(
    'CodexPulse.csproj', 'ActionButton.xaml', 'Scroll.xaml', 'Pulse.ico', 'app.manifest'
    'CallFilters.cs', 'CallIndex.cs', 'CallTable.cs', 'CallViews.cs', 'Check.cs', 'Composer.cs'
    'ContextIndex.cs', 'ContextMeter.cs', 'DashboardWindow.cs', 'Demo.cs', 'Embedded.cs'
    'Host.cs', 'HoverSheet.cs', 'Interface.cs', 'Live.cs', 'MetricTip.cs', 'Motion.cs'
    'LayoutEditor.cs', 'MetricBoard.cs', 'Overview.cs', 'PageStack.cs', 'PanelLayout.cs'
    'Panels.cs', 'PanelSettings.cs', 'Program.cs'
    'RequestTimings.cs', 'RollingValue.cs', 'SessionList.cs', 'Sources.cs', 'SpeedTrace.cs'
    'StatusStrip.cs', 'Telemetry.cs', 'TipStage.cs', 'UsageCost.cs', 'UsageReport.cs', 'UsageTrend.cs'
    'Welcome.cs', 'WheelScroll.cs'
    'GoogleSansFlex-Medium.ttf', 'GoogleSansFlex-OFL.txt', 'o200k_base.tiktoken', 'tiktoken-LICENSE.txt'
)
$codeRoot = Join-Path $root 'src/CodexPulse'
foreach ($item in Get-ChildItem -LiteralPath $codeRoot -File -Recurse) {
    $relative = [IO.Path]::GetRelativePath($codeRoot, $item.FullName)
    if ($relative -match '^(bin|obj)[\\/]' -or $item.Extension -notin '.cs', '.xaml', '.csproj') { continue }
    if ($relative -cnotin $code) { throw "Review the source allowlist for $relative." }
}
$files += $code | ForEach-Object { "src/CodexPulse/$_" }
foreach ($file in $files) {
    $original = Get-Item -LiteralPath (Join-Path $root $file) -Force
    if ($original.LinkType) { throw "Cannot package a link: $file" }
    if ($original.Extension -notin '.ttf', '.png', '.ico', '.tiktoken', '.gif') {
        $content = [IO.File]::ReadAllText($original.FullName)
        if ($content -match '(?i)\b[A-Z]:[\\/]+Users[\\/]+|[\w.+-]+@(?:qq|gmail|outlook)\.com\b|-----BEGIN (?:RSA |EC )?PRIVATE KEY-----') {
            throw "Potential local information in $file. Review it before packaging."
        }
    }
    $copy = Join-Path $source $file
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $copy))
    Copy-Item -LiteralPath $original.FullName -Destination $copy
}
if ((Get-FileHash -LiteralPath (Join-Path $source 'src/CodexPulse/o200k_base.tiktoken')).Hash -ne
    '446A9538CB6C348E3516120D7C08B09F57C36495E2ACFFFE59A5BF8B0CFB1A2D') {
    throw 'The bundled o200k_base vocabulary differs from the published checksum.'
}

function New-VerifiedArchive([string]$Directory, [string]$Destination) {
    $fileName = Split-Path -Leaf $Directory
    $archive = Join-Path $dist "$fileName.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($Directory, $archive, [IO.Compression.CompressionLevel]::Optimal, $true)
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $Destination)
    $unpacked = Join-Path $Destination $fileName
    foreach ($item in Get-ChildItem -LiteralPath $Directory -File -Recurse -Force) {
        $copy = Join-Path $unpacked ([IO.Path]::GetRelativePath($Directory, $item.FullName))
        if ((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $item.FullName).Hash) {
            throw "Archive mismatch for $($item.Name)"
        }
    }
    return $unpacked
}

$clean = New-VerifiedArchive $source (Join-Path $work 'build')
$app = Join-Path $clean 'src/CodexPulse'
$published = Join-Path $work 'published'
Write-Host "Building Codex Pulse $version from the source archive"
Push-Location -LiteralPath $clean
try {
    dotnet publish (Join-Path $clean $project) --configuration Release --runtime $rid --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:TreatWarningsAsErrors=true `
        --output $published
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
} finally {
    Pop-Location
}
$binary = Join-Path $published 'CodexPulse.exe'
if ((Get-Item -LiteralPath $binary).VersionInfo.ProductVersion -ne $version) { throw 'Version mismatch.' }
Copy-Item -LiteralPath $binary -Destination $bundle
Copy-Item -LiteralPath (Join-Path $clean 'LICENSE') -Destination $bundle
foreach ($notice in 'GoogleSansFlex-OFL.txt', 'tiktoken-LICENSE.txt') {
    Copy-Item -LiteralPath (Join-Path $app $notice) -Destination $licenses
}

# 从实际发布的桌面运行时版本取许可，不从缓存中猜测最新版本。
$assets = Get-Content -LiteralPath (Join-Path $app 'obj/project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
$config = Join-Path $app "bin/Release/$($properties.TargetFramework)/$rid/CodexPulse.runtimeconfig.json"
$frameworks = (Get-Content -LiteralPath $config -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks
foreach ($framework in $frameworks) {
    $package = "$($framework.name).Runtime.$rid".ToLowerInvariant()
    $pack = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ "$package/$($framework.version)" } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (-not $pack) { throw "Runtime pack missing for $package" }
    $notices = @(Get-ChildItem -LiteralPath $pack -File | Where-Object Name -In 'LICENSE', 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')
    if (-not ($notices.Name -match '^LICENSE')) { throw "License missing for $package" }
    foreach ($notice in $notices) {
        $target = "$($framework.name)-$($framework.version)-$($notice.BaseName).txt"
        Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenses $target)
    }
}

@"
Codex Pulse $version  |  Windows 11 x64

解压到个人可写目录，双击 CodexPulse.exe。程序已包含 .NET 桌面运行时。
首次打开可体验模拟数据、查看本机记录，或连接到已打开的 Codex 本地聊天。
点击输入框旁的状态栏查看详情，右键退出。重启前请先退出旧版。
旧版状态栏不可见时，先运行 .\CodexPulse.exe --exit 退出旧版。
在新版目录运行 .\CodexPulse.exe --welcome，开启「兼容显示」，再点「连接 Codex」。
实时估速会在本地读取可见回复，可在设置中关闭。费用按内置 API 价格估算。
程序仅读取本机记录，不上传数据。请勿公开偏好文件、诊断报告或真实会话截图。

Extract the entire folder to a user-writable location and run CodexPulse.exe.
The UI is in Simplified Chinese. No separate .NET installation is required.
Use --demo for synthetic data, --window for local history, or --welcome for setup.
Right-click the status bar to exit the embedded monitor, or run CodexPulse.exe --exit.
If the bar is invisible, run .\CodexPulse.exe --welcome, enable 兼容显示 and click 连接 Codex.
The app reads local data only. Live speed estimation reads visible replies in memory.
Prices are estimates. This unsigned community project is independent of OpenAI.

MIT license. See LICENSE and licenses/ for third-party notices.
"@ | Set-Content -LiteralPath (Join-Path $bundle 'Quickstart.txt') -Encoding utf8BOM

$portable = New-VerifiedArchive $bundle (Join-Path $work 'test')
$start = [Diagnostics.ProcessStartInfo]::new((Join-Path $portable 'CodexPulse.exe'))
$start.WorkingDirectory = $portable
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WindowStyle = 'Hidden'
$start.ArgumentList.Add('--self-test')
$start.Environment['CODEX_HOME'] = Join-Path $work 'no-sessions'
$start.Environment['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = Join-Path $work 'runtime'
$test = [Diagnostics.Process]::Start($start)
try {
    if (-not $test.WaitForExit(90000)) {
        $test.Kill()
        throw 'Self-test timed out.'
    }
    if ($test.ExitCode -ne 0) { throw "Self-test failed. Inspect $portable/pulse-error.log locally." }
} finally {
    $test.Dispose()
}
foreach ($unexpected in 'preferences.json', 'pulse-error.log') {
    if (Test-Path -LiteralPath (Join-Path $portable $unexpected)) { throw "Self-test created $unexpected" }
}
$checksums = Get-ChildItem -LiteralPath $dist -File -Filter '*.zip' | Sort-Object Name | ForEach-Object {
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $_.Name
}
$checksums | Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
Write-Host "Source rebuild, archive verification and offline self-test passed."
Write-Host "Distribution: $dist"
