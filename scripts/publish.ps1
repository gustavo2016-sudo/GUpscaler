$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'build.ps1')
$dotnet = Join-Path $projectRoot '.tools/dotnet/dotnet.exe'
$appName = ([xml](Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Product
$output = Join-Path $projectRoot 'artifacts/app'
Push-Location $projectRoot
try {
    & $dotnet publish src/GUpscaler/GUpscaler.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -o $output
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'README.txt'),(Join-Path $projectRoot 'dependencies.lock.json') -Destination $output -Force
    Copy-Item -LiteralPath (Join-Path $projectRoot 'Presets') -Destination $output -Recurse -Force
    foreach ($required in @(($appName+'.exe'),'hostfxr.dll','coreclr.dll','PresentationFramework.dll','Shaders/FSRCNNX.glsl','LICENSES/THIRD-PARTY-NOTICES.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $output $required))) { throw "Missing publish resource: $required" }
    }
    $resources = Get-ChildItem -LiteralPath $output -Recurse -File | Where-Object { $_.FullName -notmatch '[\\/](Settings|Logs)[\\/]' -and $_.Name -ne 'manifest.sha256.json' }
    $resources | ForEach-Object { [pscustomobject]@{path=$_.FullName.Substring($output.Length+1);sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash} } | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $output 'manifest.sha256.json') -Encoding utf8
    if (Test-Path -LiteralPath (Join-Path $output 'Tools')) { throw 'The installer payload must not bundle FFmpeg. Use a clean artifacts/app directory.' }
    Write-Output "Installer payload: $output"
} finally { Pop-Location }

