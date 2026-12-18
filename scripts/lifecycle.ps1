# Run after desktop.mjs, against its synthetic profile and loopback listeners only.
param([string]$App, [string]$Root)
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path -LiteralPath $Root).Path
if ($Root -notmatch '\\artifacts\\runs\\[a-f0-9]{32}\\profile$' -or
    (Resolve-Path -LiteralPath $App).Path -ne (Join-Path (Split-Path $Root) 'build\Zhiyu.exe')) { throw 'Expected an isolated desktop test' }
$key = [Text.Encoding]::UTF8.GetBytes($Root.ToUpperInvariant())
$exitName = 'Local\BGD.Zhiyu.Desktop.' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($key)) + '.Exit'
$libraries = Join-Path $Root 'libraries.json'
$original = [IO.File]::ReadAllText($libraries)
$libs = ConvertFrom-Json $original
$prefs = ConvertFrom-Json ([IO.File]::ReadAllText((Join-Path $Root 'preferences.json')))
if (!$prefs.closeToTray -or !$prefs.restoreSites -or $prefs.running.Count -ne 1 -or $prefs.running[0] -ne $libs[0].id) {
    throw 'Wrong running set after manual stops'
}
Add-Type -TypeDefinition @'
public static class ZhiyuTestWindow {
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool PostMessage(System.IntPtr hwnd, uint msg, int command, int data);
}
'@
function Wait-Until([scriptblock]$Ready, [string]$Message) {
    $end = [datetime]::UtcNow.AddSeconds(18)
    do {
        $instance.Refresh()
        if ($instance.HasExited) { throw "Unexpected desktop exit: $($instance.ExitCode)" }
        if (& $Ready) { return }
        Start-Sleep -Milliseconds 100
    } while ([datetime]::UtcNow -lt $end)
    throw $Message
}
function Quit-Desktop {
    $event = [Threading.EventWaitHandle]::OpenExisting($exitName)
    try { $null = $event.Set() } finally { $event.Dispose() }
    if (!$instance.WaitForExit(15000) -or $instance.ExitCode) { throw 'Maintenance exit failed' }
}
function Site-Ready([int]$Port, $Id=$libs[0].id) {
    try { (Invoke-RestMethod "http://127.0.0.1:$Port/api/library" -NoProxy -TimeoutSec 2).id -eq $Id }
    catch { $false }
}
$blocker = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$libs[0].port)
$arguments = "--preview `"$Root`""
$instance = $null
try {
    $blocker.Start()
    $instance = Start-Process $App "$arguments --background" -PassThru
    Wait-Until {
        if ($instance.MainWindowHandle -ne [IntPtr]::Zero) { throw 'Background launch showed a main window' }
        (ConvertFrom-Json ([IO.File]::ReadAllText($libraries)))[0].port -ne $libs[0].port
    } 'Port conflict not resolved'
    $changed = ConvertFrom-Json ([IO.File]::ReadAllText($libraries))
    $port = $changed[0].port
    if ($port -eq $libs[1].port -or !$changed[0].autoPort -or !(Site-Ready $port)) { throw 'Invalid fallback listener' }
    $inactive = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$libs[1].port)
    try { $inactive.Start() } finally { $inactive.Stop() }
    $second = Start-Process $App $arguments -PassThru
    if (!$second.WaitForExit(8000) -or $second.ExitCode) { throw 'Duplicate instance did not exit' }
    Wait-Until { $instance.MainWindowHandle -ne 0 } 'Existing window not restored'
    # A title-bar close goes through WM_SYSCOMMAND / SC_CLOSE rather than a task-manager exit.
    if (![ZhiyuTestWindow]::PostMessage($instance.MainWindowHandle,0x112,0xF060,0)) { throw 'Close command failed' }
    Wait-Until { $instance.MainWindowHandle -eq 0 } 'Close did not hide to tray'
    if (!(Site-Ready $port)) { throw 'Site stopped when hidden' }
    Quit-Desktop
    $blocker.Stop()
    $instance = Start-Process $App "$arguments --background" -PassThru
    Wait-Until { Site-Ready $port } 'New port or running state lost after real exit'
    Quit-Desktop

    # A failed port commit must release the candidate listener and not abort the rest of the queue.
    $prefs.running = @($libs[0].id,$libs[1].id)
    [IO.File]::WriteAllText((Join-Path $Root 'preferences.json'), (ConvertTo-Json $prefs))
    [IO.File]::WriteAllText($libraries,$original)
    $blocker.Start()
    $locked = [IO.File]::Open("$libraries.new", 'CreateNew', 'Write', 'None')
    try {
        $instance = Start-Process $App "$arguments --background" -PassThru
        Wait-Until { Site-Ready $libs[1].port $libs[1].id } 'Failed site blocked the next site'
        if ((Site-Ready $port) -or [IO.File]::ReadAllText($libraries) -ne $original) { throw 'Failed port change leaked state' }
        Quit-Desktop
    } finally { $locked.Dispose() }
    # The failed site is not running but still belongs to the recovery set on the next launch.
    $blocker.Stop()
    $instance = Start-Process $App "$arguments --background" -PassThru
    Wait-Until { (Site-Ready $libs[0].port) -and (Site-Ready $libs[1].port $libs[1].id) } 'Temporary failure lost recovery intent'
    Quit-Desktop
    Write-Host 'Silent restore, port persistence, failure isolation, duplicate activation, tray close and maintenance exit passed'
} finally {
    $blocker.Stop()
    foreach ($p in @($second,$instance)) {
        if ($p -and !$p.HasExited) { $p.Kill(); $p.WaitForExit() }
    }
    [IO.File]::WriteAllText($libraries,$original)
}
