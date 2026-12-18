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
function Get-NativeMachine($File) {
    $reader = New-Object IO.BinaryReader ([IO.File]::OpenRead($File))
    try {
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Invalid PE file $File" }
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x00004550) { throw "Invalid PE header $File" }
        $reader.ReadUInt16()
    } finally { $reader.Dispose() }
}
function Run-Setup($File) {
    $process = Start-Process -FilePath $File -ArgumentList '/S' -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Setup exited $($process.ExitCode)." }
}
try {
    $expectedMachine = if ($Rid -eq 'win-arm64') { 0xaa64 } else { 0x8664 }
    if ((Get-NativeMachine $setup) -ne $expectedMachine) { throw 'Setup is not a native executable for this architecture.' }
    $settingsHash = (Get-FileHash $sentinel).Hash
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
    # Reproduce a stale extraction and verify the new installer safely replaces it.
    $stale = Join-Path $install "versions\.stage-$Version-$Rid"
    New-Item -ItemType Directory -Force $stale | Out-Null
    Set-Content (Join-Path $stale 'incomplete.txt') -Value 'Interrupted extraction'
    Run-Setup $setup
    if (Test-Path $stale) { throw 'Setup did not clear its interrupted extraction.' }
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
    # A running app owns the same named mutex. An installer must fail before
    # replacing files or shortcuts, then succeed when that lock is released.
    $lock = [Threading.Mutex]::new($true, 'Local\OpenChute')
    try {
        $blocked = Start-Process $setup -ArgumentList '/S' -Wait -PassThru
        if ($blocked.ExitCode -eq 0) { throw 'Setup did not refuse an active app session.' }
        if ((Get-FileHash $installed).Hash -ne (Get-FileHash (Join-Path $bundle 'OpenChute.exe')).Hash) {
            throw 'Blocked setup altered the installed executable.'
        }
    } finally { $lock.ReleaseMutex(); $lock.Dispose() }
    Run-Setup $setup
    if (!(Test-Path $installed) -or !(Test-Path $sentinel)) { throw 'Reinstall lost installed files or settings.' }
    Run-Setup (Join-Path $install 'Uninstall.exe')
    # The native uninstaller moves execution out of the installed directory before
    # removing it. Wait for the worker to finish rather than treating a launcher exit
    # as a completed uninstall.
    $deadline = (Get-Date).AddSeconds(45)
    while (((Test-Path $registration) -or (Test-Path (Join-Path $install 'Uninstall.exe'))) -and
        (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    if ((Test-Path $installed) -or (Test-Path $registration) -or (Test-Path $shortcut) -or
        ($oldExecutable -and (Test-Path $oldExecutable))) {
        throw 'Uninstall left application files, registration, or shortcut.'
    }
    if (!(Test-Path $sentinel) -or (Get-FileHash $sentinel).Hash -ne $settingsHash) { throw 'Uninstall changed user settings.' }
    Write-Host "PASS $Rid clean per-user install, executable checksum, shortcut, same-version reinstall, uninstall, and settings preservation."
} finally {
    Remove-Item $sentinel -ErrorAction SilentlyContinue
}
