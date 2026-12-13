$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'prepare-dependencies.ps1')
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/cli'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.tools/nuget'
$dotnet = Join-Path $projectRoot '.tools/dotnet/dotnet.exe'
Push-Location $projectRoot
try {
    & $dotnet restore GUpscaler.sln
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    & $dotnet build GUpscaler.sln -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    & $dotnet run --project tests/GUpscaler.Tests -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    & $dotnet run --project tests/GUpscaler.Tests -c Release --no-build -- --export-presets Presets
    if ($LASTEXITCODE -ne 0) { throw 'Preset examples could not be generated.' }
} finally { Pop-Location }
