<#
.SYNOPSIS
    Publishes the client, CLI and API Server for every supported platform.

.DESCRIPTION
    Every target is published self-contained, so the user installs nothing: the
    .NET runtime travels inside the binary. With PublishSingleFile the result
    is a single executable per platform.

.EXAMPLE
    ./build/publish-all.ps1
    ./build/publish-all.ps1 -Configuration Release
#>
[CmdletBinding()]
param(
    [string] $Configuration = "Release",
    [string] $OutputRoot = "artifacts"
)

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "../src/FesticalDoomsday.Client/FesticalDoomsday.Client.csproj"
$cliProject = Join-Path $PSScriptRoot "../tools/FesticalDoomsday.Cli/FesticalDoomsday.Cli.csproj"
$wpfProject = Join-Path $PSScriptRoot "../src/FesticalDoomsday.Client.Wpf/FesticalDoomsday.Client.Wpf.csproj"
$serverProject = Join-Path $PSScriptRoot "../src/FesticalDoomsday.Server/FesticalDoomsday.Server.csproj"
$serverSettingTemplate = Join-Path $PSScriptRoot "../src/FesticalDoomsday.Server/setting.template.json"
$solution = Join-Path $PSScriptRoot "../FesticalDoomsdayClient.sln"
$targets = @(
    @{ Rid = "win-x64";   Folder = "windows-x64" },
    @{ Rid = "linux-x64"; Folder = "linux-x64" },
    @{ Rid = "osx-arm64"; Folder = "macos-arm64" },
    @{ Rid = "osx-x64";   Folder = "macos-x64" }
)

$root = if ([System.IO.Path]::IsPathRooted($OutputRoot)) { $OutputRoot } else { Join-Path $PSScriptRoot "../$OutputRoot" }
New-Item -ItemType Directory -Force -Path $root | Out-Null

# Il2CppDumper ships loose in an "App Data" folder next to the executable
# (single-file publish would otherwise bundle the Content files inside the
# exe where the runner cannot execute them from). Copy it into every
# publish output so the folder sits beside the app binary.
function Copy-AppData([string] $OutDir) {
    $src = Join-Path $PSScriptRoot "../src/FesticalDoomsday.Client.Core/App Data"
    if (-not (Test-Path $src)) {
        throw "App Data folder not found at $src; refusing to publish without the bundled Il2CppDumper."
    }
    $dest = Join-Path $OutDir "App Data"
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -Recurse -Force (Join-Path $src "*") $dest
    Write-Host "    + App Data\Il2CppDumper bundled next to the executable"
}

function Assert-PublishedBinary([string] $OutDir, [string] $BinaryName) {
    $expected = Join-Path $OutDir $BinaryName
    if (-not (Test-Path $expected)) { throw "publish produced no executable: $expected" }
    $dumper = Join-Path $OutDir "App Data/Il2CppDumper/Il2CppDumper.exe"
    if (-not (Test-Path $dumper)) { throw "publish produced no bundled Il2CppDumper: $dumper" }
}

function Assert-ServerPublished([string] $OutDir, [string] $BinaryName) {
    Assert-PublishedBinary $OutDir $BinaryName
    $setting = Join-Path $OutDir "setting.json"
    if (-not (Test-Path $setting)) {
        throw "server publish produced no default setting.json next to the executable: $setting"
    }
}

Write-Host "==> Build solution" -ForegroundColor Cyan
dotnet build $solution --configuration $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw "solution build failed" }

foreach ($target in $targets) {
    $out = Join-Path $root $target.Folder
    $exeSuffix = if ($target.Rid -like "win-*") { ".exe" } else { "" }
    Write-Host "==> $($target.Rid)" -ForegroundColor Cyan
    dotnet publish $project `
        --configuration $Configuration `
        --runtime $target.Rid `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=none `
        -p:PublishTrimmed=false `
        --output $out
    if ($LASTEXITCODE -ne 0) { throw "publish failed for $($target.Rid)" }
    Copy-AppData $out
    Assert-PublishedBinary $out "FesticalDoomsdayClient$exeSuffix"

    $cliOut = Join-Path $root "$($target.Folder)-cli"
    dotnet publish $cliProject `
        --configuration $Configuration `
        --runtime $target.Rid `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=none `
        -p:PublishTrimmed=false `
        --output $cliOut
    if ($LASTEXITCODE -ne 0) { throw "CLI publish failed for $($target.Rid)" }
    Copy-AppData $cliOut
    Assert-PublishedBinary $cliOut "FesticalDoomsdayClient.Cli$exeSuffix"

    $serverOut = Join-Path $root "$($target.Folder)-server"
    dotnet publish $serverProject `
        --configuration $Configuration `
        --runtime $target.Rid `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=none `
        -p:PublishTrimmed=false `
        --output $serverOut
    if ($LASTEXITCODE -ne 0) { throw "Server publish failed for $($target.Rid)" }
    Copy-AppData $serverOut
    $settingPath = Join-Path $serverOut "setting.json"
    if (-not (Test-Path $settingPath)) {
        Copy-Item $serverSettingTemplate $settingPath
    }
    Assert-ServerPublished $serverOut "FesticalDoomsday.Server$exeSuffix"
}

$wpfOut = Join-Path $root "windows-x64-wpf"
Write-Host "==> Windows x64 WPF" -ForegroundColor Cyan
dotnet publish $wpfProject `
    --configuration $Configuration `
    --runtime "win-x64" `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:PublishTrimmed=false `
    --output $wpfOut
if ($LASTEXITCODE -ne 0) { throw "WPF publish failed" }
Copy-AppData $wpfOut
Assert-PublishedBinary $wpfOut "FesticalDoomsdayClient.Wpf.exe"

Write-Host ""
Write-Host "Published to $root" -ForegroundColor Green
Get-ChildItem -Path $root -Recurse -File |
    Where-Object { $_.Name -like "FesticalDoomsdayClient*" -or $_.Name -like "FesticalDoomsday.Server*" -or $_.Name -eq "setting.json" } |
    Select-Object FullName, @{ Name = "MB"; Expression = { [math]::Round($_.Length / 1MB, 1) } }
