<#
.SYNOPSIS
    Publishes the client for every supported platform.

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
$project = Join-Path $PSScriptRoot "..\src\FesticalDoomsday.Client\FesticalDoomsday.Client.csproj"
$cliProject = Join-Path $PSScriptRoot "..\tools\FesticalDoomsday.Cli\FesticalDoomsday.Cli.csproj"
$coreProject = Join-Path $PSScriptRoot "..\src\FesticalDoomsday.Client.Core\FesticalDoomsday.Client.Core.csproj"
$wpfProject = Join-Path $PSScriptRoot "..\src\FesticalDoomsday.Client.Wpf\FesticalDoomsday.Client.Wpf.csproj"
$solution = Join-Path $PSScriptRoot "..\FesticalDoomsdayClient.sln"
$targets = @(
    @{ Rid = "win-x64";   Folder = "windows-x64";   Archive = "FesticalDoomsdayClient-windows-x64.zip" },
    @{ Rid = "linux-x64"; Folder = "linux-x64";     Archive = "FesticalDoomsdayClient-linux-x64.tar.gz" },
    @{ Rid = "osx-arm64"; Folder = "macos-arm64";   Archive = "FesticalDoomsdayClient-macos-arm64.tar.gz" },
    @{ Rid = "osx-x64";   Folder = "macos-x64";     Archive = "FesticalDoomsdayClient-macos-x64.tar.gz" }
)

$root = Join-Path $PSScriptRoot "..\$OutputRoot"
New-Item -ItemType Directory -Force -Path $root | Out-Null

Write-Host "==> Build solution" -ForegroundColor Cyan
dotnet build $solution --configuration $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw "solution build failed" }

$libraryOut = Join-Path $root "library"
New-Item -ItemType Directory -Force -Path $libraryOut | Out-Null
$coreAssembly = Join-Path (Split-Path $coreProject -Parent) "bin\$Configuration\net10.0\FesticalDoomsday.Client.Core.dll"
Copy-Item -LiteralPath $coreAssembly -Destination $libraryOut -Force

foreach ($target in $targets) {
    $out = Join-Path $root $target.Folder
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

Write-Host ""
Write-Host "Published to $root" -ForegroundColor Green
Get-ChildItem -Path $root -Recurse -File |
    Where-Object {
        ($_.Extension -in ".exe", ".dll", "") -and
        ($_.Name -like "FesticalDoomsdayClient*" -or $_.Name -eq "FesticalDoomsday.Client.Core.dll")
    } |
    Select-Object FullName, @{ Name = "MB"; Expression = { [math]::Round($_.Length / 1MB, 1) } }
