$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$projectRoot = Split-Path $PSScriptRoot -Parent
$manifest = Get-Content -LiteralPath (Join-Path $projectRoot 'dependencies.lock.json') -Raw | ConvertFrom-Json
$toolsRoot = Join-Path $projectRoot '.tools'
New-Item -ItemType Directory -Path $toolsRoot,(Join-Path $projectRoot 'Tools'),(Join-Path $projectRoot 'Shaders') -Force | Out-Null
function Assert-Hash($path,$algorithm,$expected) {
    if (-not (Test-Path -LiteralPath $path) -or (Get-FileHash -LiteralPath $path -Algorithm $algorithm).Hash -ne $expected) { throw "Dependency hash mismatch: $path" }
}
if (-not (Test-Path -LiteralPath (Join-Path $toolsRoot 'dotnet/dotnet.exe'))) {
    $sdkZip = Join-Path $toolsRoot 'dotnet-sdk.zip'
    Invoke-WebRequest -Uri $manifest.sdk.url -OutFile $sdkZip
    Assert-Hash $sdkZip SHA512 $manifest.sdk.sha512
    Expand-Archive -LiteralPath $sdkZip -DestinationPath (Join-Path $toolsRoot 'dotnet') -Force
}
if (-not (Test-Path -LiteralPath (Join-Path $projectRoot 'Tools/ffmpeg.exe')) -or -not (Test-Path -LiteralPath (Join-Path $projectRoot 'Tools/ffprobe.exe'))) {
    $archive = Join-Path $toolsRoot 'ffmpeg.7z'
    Invoke-WebRequest -Uri $manifest.ffmpeg.archive -OutFile $archive
    Assert-Hash $archive SHA256 $manifest.ffmpeg.archiveSha256
    $destination = Join-Path $toolsRoot 'ffmpeg-unpack'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    $sevenZip = Get-Command 7z -ErrorAction SilentlyContinue
    if ($sevenZip) { & $sevenZip.Source x -y ('-o'+$destination) $archive | Out-Null }
    else { & tar -xf $archive -C $destination }
    if ($LASTEXITCODE -ne 0) { throw 'Cannot extract FFmpeg. Install 7-Zip for this build step, or unpack the pinned archive into Tools/.' }
    foreach ($name in @('ffmpeg.exe','ffprobe.exe')) {
        Copy-Item -LiteralPath (Join-Path $destination ('ffmpeg-'+$manifest.ffmpeg.version+'-full_build/bin/'+$name)) -Destination (Join-Path $projectRoot ('Tools/'+$name))
    }
}
Assert-Hash (Join-Path $projectRoot 'Tools/ffmpeg.exe') SHA256 $manifest.ffmpeg.ffmpegSha256
Assert-Hash (Join-Path $projectRoot 'Tools/ffprobe.exe') SHA256 $manifest.ffmpeg.ffprobeSha256
$shader = Join-Path $projectRoot 'Shaders/FSRCNNX.glsl'
if (-not (Test-Path -LiteralPath $shader)) { Invoke-WebRequest -Uri $manifest.shader.url -OutFile $shader }
Assert-Hash $shader SHA256 $manifest.shader.sha256
Write-Output 'Pinned SDK, FFmpeg, FFprobe and shader are ready.'
