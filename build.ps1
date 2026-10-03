<#
.SYNOPSIS
    把 GPT-SoVITS 角色训练流水线打包成可分发的单文件 exe。

.DESCRIPTION
    两种打包模式：

    selfcontained（默认）
        自带 .NET 运行时，目标机器什么都不用装，双击就能跑。压缩后约 70 MB。

    framework
        依赖目标机器已安装 .NET 8 桌面运行时，体积只有约 3 MB。

    打包结果放在 .\dist\ 下，默认同时产出一个同名 zip 便于直接发给别人。

.PARAMETER Mode
    selfcontained 或 framework。

.PARAMETER Configuration
    生成配置，默认 Release。

.PARAMETER Runtime
    目标运行时标识，默认 win-x64。

.PARAMETER NoZip
    只产出目录，不额外打 zip。

.EXAMPLE
    .\build.ps1
    打包自包含版本并压缩。

.EXAMPLE
    .\build.ps1 -Mode framework -NoZip
    只打包依赖运行时的精简版本，不压缩。
#>
param(
    [ValidateSet('selfcontained', 'framework')]
    [string]$Mode = 'selfcontained',

    [string]$Configuration = 'Release',

    [string]$Runtime = 'win-x64',

    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$project = Join-Path $root 'GSVTrainer.csproj'

# 版本号取自 csproj，避免脚本和项目各写一份
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if (-not $version) { $version = '0.0.0' }

$name = "GSVTrainer-$version-$Mode"
$distRoot = Join-Path $root 'dist'
$output = Join-Path $distRoot $name
$zipPath = Join-Path $distRoot "$name.zip"

Push-Location $root
try {
    if (Test-Path $output) { Remove-Item $output -Recurse -Force }
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    New-Item -ItemType Directory -Path $output -Force | Out-Null

    $arguments = @(
        'publish', $project,
        '-c', $Configuration,
        '-r', $Runtime,
        '-o', $output,
        '--nologo',
        '-p:PublishSingleFile=true',
        '-p:DebugType=none',
        # WPF 带 5 个原生 DLL（wpfgfx、PresentationNative 等），不设这个就会散在 exe 外面
        '-p:IncludeNativeLibrariesForSelfExtract=true'
    )

    # 必须用 MSBuild 属性而不是 --self-contained 开关：
    # 配合 -r 时那个开关不生效，运行时会被一并打进框架依赖版（实测 134 MB）。
    if ($Mode -eq 'selfcontained') {
        $arguments += '-p:SelfContained=true'
        # 压缩能砍掉一半体积，代价是首次启动稍慢
        $arguments += '-p:EnableCompressionInSingleFile=true'
    }
    else {
        $arguments += '-p:SelfContained=false'
    }

    Write-Host "正在打包 $name …" -ForegroundColor Cyan
    & dotnet @arguments

    if ($LASTEXITCODE -ne 0) {
        throw "打包失败，退出码 $LASTEXITCODE"
    }

    $exe = Join-Path $output 'GSVTrainer.exe'
    if (-not (Test-Path $exe)) {
        throw "打包结束但没有找到 $exe"
    }

    $sizeMb = (Get-Item $exe).Length / 1MB
    $stray = Get-ChildItem $output -File | Where-Object { $_.Name -ne 'GSVTrainer.exe' }
    if ($stray) {
        throw "输出目录里还有 exe 以外的文件，单文件打包没生效：$($stray.Name -join '、')"
    }

    if ($Mode -eq 'framework' -and $sizeMb -gt 20) {
        throw "框架依赖版不该有 $('{0:N1}' -f $sizeMb) MB，运行时被打进去了；检查 SelfContained 属性。"
    }

    if ($Mode -eq 'selfcontained' -and $sizeMb -lt 20) {
        throw "自包含版只有 $('{0:N1}' -f $sizeMb) MB，运行时没被打进去；检查 SelfContained 属性。"
    }

    if (-not $NoZip) {
        Write-Host "正在压缩 …" -ForegroundColor Cyan
        Compress-Archive -Path $exe -DestinationPath $zipPath -CompressionLevel Optimal
    }

    Write-Host ''
    Write-Host "打包完成：$Mode" -ForegroundColor Green
    Write-Host ("  可执行文件  {0}  ({1:N1} MB)" -f $exe, ((Get-Item $exe).Length / 1MB))
    if (-not $NoZip) {
        Write-Host ("  压缩包      {0}  ({1:N1} MB)" -f $zipPath, ((Get-Item $zipPath).Length / 1MB))
    }

    if ($Mode -eq 'selfcontained') {
        Write-Host '  目标机器不需要安装任何运行时。' -ForegroundColor DarkGray
    }
    else {
        Write-Host '  目标机器需要 .NET 8 桌面运行时（Desktop Runtime）。' -ForegroundColor DarkGray
    }
}
finally {
    Pop-Location
}
