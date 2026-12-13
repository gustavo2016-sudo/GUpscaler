$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'publish.ps1')
$lock = Get-Content -LiteralPath (Join-Path $projectRoot 'dependencies.lock.json') -Raw | ConvertFrom-Json
$compiler = Join-Path $projectRoot '.tools/inno/ISCC.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $download = Join-Path $projectRoot '.tools/innosetup-7.1.1-x64.exe'
    if (-not (Test-Path -LiteralPath $download)) { Invoke-WebRequest -Uri $lock.innoSetup.url -OutFile $download }
    if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $lock.innoSetup.sha256) { throw 'Inno Setup SHA-256 mismatch.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $download
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Pyrsys B\.V\.') { throw 'Inno Setup publisher verification failed.' }
    $arguments = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CURRENTUSER','/PORTABLE=1',('/DIR="'+(Join-Path $projectRoot '.tools/inno')+'"'))
    $process = Start-Process -FilePath $download -ArgumentList $arguments -PassThru -Wait -WindowStyle Hidden
    if ($process.ExitCode -ne 0) { throw 'Inno compiler preparation failed.' }
}
$version = ([xml](Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$arguments = @('/Qp',('/DAppVersion='+$version),('/DSourceDir='+(Join-Path $projectRoot 'artifacts/app')),('/DOutputDir='+(Join-Path $projectRoot 'artifacts/release')),(Join-Path $projectRoot 'installer/GUpscaler.iss'))
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
$installer = Join-Path $projectRoot 'artifacts/release/GUpscaler-Setup.exe'
$hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
($hash+'  GUpscaler-Setup.exe') | Set-Content -LiteralPath ($installer+'.sha256') -Encoding ascii
Write-Output "Installer: $installer"
