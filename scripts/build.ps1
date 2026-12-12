<#
    BlurCast build helper.
    Usage:
      powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
      powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1 -SkipSelfTest
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipSelfTest
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

Write-Host "== BlurCast build ($Configuration) ==" -ForegroundColor Cyan
dotnet build .\BlurCast.sln -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

if (-not $SkipSelfTest) {
    Write-Host "== Real capture + GPU blur self-test ==" -ForegroundColor Cyan
    dotnet run --project .\tests\BlurCast.Smoke\BlurCast.Smoke.csproj -c $Configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw "Self-test failed (exit $LASTEXITCODE)." }
}

Write-Host "Build finished successfully." -ForegroundColor Green
