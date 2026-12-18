param(
    [Parameter(Mandatory=$true)][string]$Rid,
    [Parameter(Mandatory=$true)][string]$Version,
    [string]$BaselineSetup,
    [string]$BaselineVersion = '0.2.1'
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..'
$setup = Join-Path $root "artifacts\OpenChute-$Version-$Rid-setup.exe"
$bundle = Join-Path $root "artifacts\OpenChute-$Version-$Rid"
$install = Join-Path $env:LOCALAPPDATA 'Programs\OpenChute'
$installed = Join-Path $install "versions\$Version-$Rid\OpenChute.exe"
$registration = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenChute'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'OpenChute.lnk'
$settings = Join-Path $env:LOCALAPPDATA 'OpenChute'
if ((Test-Path $registration) -or (Test-Path $install)) {
    throw 'Installer smoke test requires a fresh QA account.'
}
New-Item -ItemType Directory -Force $settings | Out-Null
$sentinel = Join-Path $settings ('installer-test-' + [Guid]::NewGuid().ToString('N'))
Set-Content -Path $sentinel -Value 'Settings must survive install and uninstall.'
function Run-Setup($File) {
    $process = Start-Process -FilePath $File -ArgumentList '/S' -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Setup exited $($process.ExitCode)." }
}
try {
    $oldExecutable = $null
    if ($BaselineSetup) {
        Run-Setup $BaselineSetup
        $oldExecutable = Join-Path $install "versions\$BaselineVersion-$Rid\OpenChute.exe"
        if (!(Test-Path $oldExecutable) -or (Get-ItemProperty $registration).DisplayVersion -ne $BaselineVersion) {
            throw 'Baseline installation did not complete.'
        }
        $oldLink = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
        if ($oldLink.TargetPath -ne $oldExecutable) { throw 'Baseline shortcut is incorrect.' }
        Write-Host "PASS $Rid installation of previous public version $BaselineVersion."
    }
    Run-Setup $setup
    if (!(Test-Path $installed)) { throw 'Installed executable missing.' }
    if ((Get-FileHash $installed).Hash -ne (Get-FileHash (Join-Path $bundle 'OpenChute.exe')).Hash) {
        throw 'Installed executable differs from packaged executable.'
    }
    $registered = Get-ItemProperty $registration
    if ($registered.DisplayVersion -ne $Version -or $registered.InstallLocation -ne $install) {
        throw 'Installed Apps registration is incorrect.'
    }
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
    if ($link.TargetPath -ne $installed) { throw 'Start Menu shortcut is incorrect.' }
    if ($oldExecutable) {
        $previousShortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'OpenChute (previous version).lnk'
        $previous = (New-Object -ComObject WScript.Shell).CreateShortcut($previousShortcut)
        if (!(Test-Path $oldExecutable) -or $previous.TargetPath -ne $oldExecutable) {
            throw 'Upgrade did not retain previous version and recovery shortcut.'
        }
        if (!(Test-Path $sentinel)) { throw 'Upgrade removed user settings.' }
        Write-Host "PASS $Rid upgrade from $BaselineVersion to $Version."
    }
    Run-Setup $setup
    if (!(Test-Path $installed) -or !(Test-Path $sentinel)) { throw 'Reinstall lost installed files or settings.' }
    Run-Setup (Join-Path $install 'Uninstall.exe')
    if ((Test-Path $installed) -or (Test-Path $registration) -or (Test-Path $shortcut) -or
        ($oldExecutable -and (Test-Path $oldExecutable))) {
        throw 'Uninstall left application files, registration, or shortcut.'
    }
    if (!(Test-Path $sentinel)) { throw 'Uninstall removed user settings.' }
    Write-Host "PASS $Rid clean per-user install, executable checksum, shortcut, same-version reinstall, uninstall, and settings preservation."
} finally {
    Remove-Item $sentinel -ErrorAction SilentlyContinue
}
