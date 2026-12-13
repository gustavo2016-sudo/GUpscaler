$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$installer = Join-Path $projectRoot 'artifacts/release/GUpscaler-Setup.exe'
$registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{26508BED-5899-4873-8901-15276A4A6D45}_is1'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'GUpscaler.lnk'
if ((Test-Path -LiteralPath $registry) -or (Test-Path -LiteralPath $shortcut)) { throw 'GUpscaler is already installed. Run installer QA in a clean Windows user to avoid changing your installation.' }
$destination = Join-Path $projectRoot ('artifacts/installed check ç ('+[Guid]::NewGuid().ToString('N')+')')
$resolved = [IO.Path]::GetFullPath($destination)
if (-not $resolved.StartsWith(([IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts'))+'\'),[StringComparison]::OrdinalIgnoreCase)) { throw 'QA target escaped artifacts.' }
$arguments = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS','/TASKS=',('/DIR="'+$resolved+'"'),('/LOG="'+$resolved+'.log"'))
try {
    $installed = Start-Process -FilePath $installer -ArgumentList $arguments -PassThru -Wait -WindowStyle Hidden
    if ($installed.ExitCode -ne 0) { throw "Installer failed: $($installed.ExitCode)" }
    if (-not (Test-Path -LiteralPath (Join-Path $resolved 'unins000.exe'))) { throw 'Uninstaller missing.' }
    if ((Get-ItemProperty -LiteralPath $registry).InstallLocation.TrimEnd('\') -ne $resolved) { throw 'Apps & Features registration points to the wrong folder.' }
    if (Test-Path -LiteralPath (Join-Path $resolved 'Tools')) { throw 'Installer unexpectedly bundled FFmpeg.' }
    $exe = Join-Path $resolved 'GUpscaler.exe'
    $image = Join-Path $projectRoot 'artifacts/installed-ui.png'
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.ArgumentList.Add('--render-ui')
    $start.ArgumentList.Add($image)
    $process = [Diagnostics.Process]::Start($start)
    if (-not $process.WaitForExit(90000)) { $process.Kill($true); throw 'Installed UI check timed out.' }
    if ($process.ExitCode -ne 0) { throw ('Installed UI check failed: '+(Get-Content -LiteralPath ($image+'.error.txt') -Raw)) }
    Get-Content -LiteralPath ($image+'.checks.txt')
    'PASS installer: custom Unicode folder, Apps & Features registration, native WPF UI and no bundled FFmpeg.'
    $second = Start-Process -FilePath $installer -ArgumentList $arguments -PassThru -Wait -WindowStyle Hidden
    if ($second.ExitCode -ne 0) { throw 'Installing over an existing version failed.' }
    'PASS install over existing version.'
} finally {
    $uninstaller = Join-Path $resolved 'unins000.exe'
    if (Test-Path -LiteralPath $uninstaller) {
        $removed = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -PassThru -Wait -WindowStyle Hidden
        if ($removed.ExitCode -ne 0) { throw 'QA uninstall failed.' }
    }
}
if (Test-Path -LiteralPath $registry) { throw 'Uninstall registration remained after removing the QA install.' }
if (Test-Path -LiteralPath (Join-Path $resolved 'GUpscaler.exe')) { throw 'Uninstaller did not remove its executable.' }
'PASS uninstall removes app registration and binaries.'
