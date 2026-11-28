param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src/AsicFleetManager/AsicFleetManager.csproj'

# WPF требует self-contained Windows runtime для автономной поставки.
dotnet publish $project `
    --configuration Release `
    --runtime $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish завершился с кодом $LASTEXITCODE"
}

Write-Host "Готово: src/AsicFleetManager/bin/Release/net10.0-windows/$Runtime/publish/AsicFleetManager.exe"
