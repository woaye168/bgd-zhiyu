param([Parameter(Mandatory)][string]$Setup, [switch]$TestInstall)
$ErrorActionPreference = 'Stop'
$id = if ($TestInstall) { 'BGD.Zhiyu.IsolatedTest' } else { 'BGD.Zhiyu' }
$name = if ($TestInstall) { '知屿安装测试' } else { '知屿' }
$reg = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${id}_is1"
$link = Join-Path ([Environment]::GetFolderPath('Programs')) "$name.lnk"
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) "$name.lnk"
if ((Test-Path $reg) -or (Test-Path $link) -or (Test-Path $desktop)) { throw 'An existing installation must not be modified' }
if (!$TestInstall -and $env:GITHUB_ACTIONS -ne 'true') { throw 'Use a separate -TestInstall build outside CI' }
$root = Join-Path ([IO.Path]::GetDirectoryName((Resolve-Path $Setup).Path)) "test-$([guid]::NewGuid().ToString('N'))"
$target = Join-Path $root '知屿 Test'
$app = Join-Path $target 'Zhiyu.exe'
$uninstall = Join-Path $target 'unins000.exe'
$flags = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
function Invoke-CheckedProcess([string]$Exe, [string]$Arguments) {
    $process = Start-Process -FilePath $Exe -ArgumentList $Arguments -Wait -PassThru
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
    # The uninstaller must keep both external profile data and any user-created files.
    Set-Content -LiteralPath "$target/用户文件.md" -Value 'keep'
} finally {
    if (Test-Path -LiteralPath $uninstall) { Invoke-CheckedProcess $uninstall $flags }
}
foreach ($path in @($app, $reg, $link, $desktop)) {
    if (Test-Path -LiteralPath $path) { throw "Not removed by uninstall: $path" }
}
if (!(Test-Path "$root/profile/libraries.json") -or !(Test-Path "$target/用户文件.md")) { throw 'User content lost' }
Write-Host 'Verified silent install, shortcuts, installed smoke test, uninstall and data retention.'
