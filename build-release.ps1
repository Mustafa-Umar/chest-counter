<#
.SYNOPSIS
  Builds the downloadable release: one ChestCounter.exe that runs without installing anything,
  plus a zip with the exe, a quick-start text file and the licenses.

.EXAMPLE
  ./build-release.ps1                  # version from the .csproj
  ./build-release.ps1 -Version 1.2.0   # used by the GitHub release workflow
#>
param(
    [string]$Version,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$appProject = 'src/ChestCounter.App/ChestCounter.App.csproj'
if (-not $Version) {
    $Version = ([xml](Get-Content $appProject)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
$Version = $Version.TrimStart('v')
Write-Host "Building Chest Counter $Version" -ForegroundColor Cyan

if (-not $SkipTests) {
    dotnet test tests/ChestCounter.Tests -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}

$out = Join-Path $PSScriptRoot 'release'
$stage = Join-Path $out 'ChestCounter'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

# Self-contained single file: the .NET runtime is inside the exe, so users don't install anything.
dotnet publish $appProject -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:Version=$Version `
    -o $stage
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

Copy-Item LICENSE, THIRD-PARTY-NOTICES.md $stage
Copy-Item docs/QUICK-START.txt (Join-Path $stage 'QUICK-START.txt')

$exe = Join-Path $out 'ChestCounter.exe'
Copy-Item (Join-Path $stage 'ChestCounter.exe') $exe
$zip = Join-Path $out "ChestCounter-v$Version-win-x64.zip"
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip

$sums = foreach ($f in @($exe, $zip)) {
    "{0}  {1}" -f (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path $f -Leaf)
}
$sums | Set-Content (Join-Path $out 'SHA256SUMS.txt') -Encoding ascii

Write-Host ''
Write-Host 'Release files:' -ForegroundColor Green
Get-ChildItem $out -File | ForEach-Object { '  {0,-34} {1,6:N1} MB' -f $_.Name, ($_.Length / 1MB) }
