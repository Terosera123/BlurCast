<#
    BlurCast publish helper: creates a self-contained single-file Windows x64 EXE.
    Usage:
      powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
      powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1 -Zip
#>
param(
    [switch]$Zip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$output = Join-Path $root 'dist\BlurCast-win-x64'
Write-Host "== Publishing BlurCast to $output ==" -ForegroundColor Cyan
if (Test-Path $output) { Remove-Item $output -Recurse -Force }

dotnet publish .\src\BlurCast.App\BlurCast.App.csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishTrimmed=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $output
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

$exe = Join-Path $output 'BlurCast.exe'
if (-not (Test-Path $exe)) { throw "Published EXE not found: $exe" }
Write-Host "EXE: $exe ($([math]::Round((Get-Item $exe).Length / 1MB, 1)) MB)" -ForegroundColor Green

if ($Zip) {
    $zipPath = Join-Path $root 'dist\BlurCast-win-x64.zip'
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zipPath
    Write-Host "ZIP: $zipPath" -ForegroundColor Green
}
