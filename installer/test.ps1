param([Parameter(Mandatory)][string]$Setup, [switch]$TestInstall)
$ErrorActionPreference = 'Stop'
$id = if ($TestInstall) { 'BGD.Zhiyu.IsolatedTest' } else { 'BGD.Zhiyu' }
$name = if ($TestInstall) { '知屿安装测试' } else { '知屿' }
$reg = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${id}_is1"
$testKey = 'Software\BGD.Zhiyu.IsolatedTest'
if ($TestInstall -and (Test-Path "HKCU:\$testKey")) { throw 'Test registry path already exists' }
$link = Join-Path ([Environment]::GetFolderPath('Programs')) "$name.lnk"
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) "$name.lnk"
if ((Test-Path $reg) -or (Test-Path $link) -or (Test-Path $desktop)) { throw 'An existing installation must not be modified' }
if (!$TestInstall -and $env:GITHUB_ACTIONS -ne 'true') { throw 'Use a separate -TestInstall build outside CI' }
$root = Join-Path ([IO.Path]::GetDirectoryName((Resolve-Path $Setup).Path)) "test-$([guid]::NewGuid().ToString('N'))"
$target = Join-Path $root '知屿 Test'
$app = Join-Path $target 'Zhiyu.exe'
$uninstall = Join-Path $target 'unins000.exe'
$flags = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
$run = $null
function Invoke-CheckedProcess([string]$Exe, [string]$Arguments, [switch]$ExpectExitSignal) {
    $listener = $null
    if ($ExpectExitSignal) {
        if (!$TestInstall) { throw 'Exit signal tests require an isolated installer' }
        $created = $false
        $desktopMutex = [Threading.Mutex]::new($false, "Local\$id.Desktop", [ref]$created)
        if (!$created) { $desktopMutex.Dispose(); throw 'Test desktop mutex is already in use' }
        $signal = [Threading.EventWaitHandle]::new($false, 'AutoReset', "Local\$id.Desktop.Exit", [ref]$created)
        if (!$created) { $signal.Dispose(); $desktopMutex.Dispose(); throw 'Test desktop event is already in use' }
        $listener = Start-ThreadJob -ArgumentList $signal,$desktopMutex -ScriptBlock {
            param($eventHandle,$mutex)
            try {
                if (!$eventHandle.WaitOne(30000)) { throw 'Installer did not ask the tray application to exit' }
            } finally {
                $eventHandle.Dispose()
                $mutex.Dispose()
            }
        }
    }
    try {
        # Inno's uninstaller delegates to another process. Wait for both.
        $process = Start-Process -FilePath $Exe -ArgumentList $Arguments -Wait -PassThru
    } finally {
        if ($listener) { Receive-Job $listener -Wait -AutoRemoveJob }
    }
    if ($process.ExitCode -ne 0) { throw "$Exe failed with code $($process.ExitCode)" }
}
try {
    Invoke-CheckedProcess $Setup "$flags /TASKS=desktopicon /DIR=`"$target`""
    foreach ($path in @($app, $uninstall, $reg, $link, $desktop, "$target/INSTALLER-NOTICE.txt")) {
        if (!(Test-Path -LiteralPath $path)) { throw "Missing installation entry $path" }
    }
    $entry = Get-ItemProperty $reg
    if ($entry.InstallLocation.TrimEnd('\') -ne $target) { throw 'Unexpected installation directory' }
    if ($entry.DisplayName -ne $name) { throw 'Unexpected uninstall display name' }
    Invoke-CheckedProcess $app "--smoke `"$root/profile`""
    if ($TestInstall) {
        # The isolated installer uses a private key, never the real Windows Run key.
        $run = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("$testKey\Run")
        $command = "`"$app`" --background"
        $run.SetValue($id, $command)
        Invoke-CheckedProcess $Setup "$flags /TASKS=desktopicon /DIR=`"$target`"" -ExpectExitSignal
        if ($run.GetValue($id) -ne $command) { throw 'Login setting lost during upgrade' }
    }
    # The uninstaller must keep both external profile data and any user-created files.
    Set-Content -LiteralPath "$target/用户文件.md" -Value 'keep'
} finally {
    try {
        if (Test-Path -LiteralPath $uninstall) { Invoke-CheckedProcess $uninstall $flags -ExpectExitSignal:($null -ne $run) }
        if ($run -and $null -ne $run.GetValue($id)) { throw 'Login setting not removed on uninstall' }
    } finally {
        if ($run) {
            $run.DeleteValue($id, $false)
            $run.Dispose()
            [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey("$testKey\Run", $false)
            [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($testKey, $false)
        }
    }
}
foreach ($path in @($app, $reg, $link, $desktop)) {
    if (Test-Path -LiteralPath $path) { throw "Not removed by uninstall: $path" }
}
if (!(Test-Path "$root/profile/libraries.json") -or !(Test-Path "$target/用户文件.md")) { throw 'User content lost' }
Write-Host 'Verified silent install, shortcuts, installed smoke test, uninstall and data retention.'
