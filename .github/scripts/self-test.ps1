# Runs markdowny's built-in UI self-test against a published build: starts the real app, exercises
# files, editing, outline and preview, prints the log, and exits with the app's exit code.
param([Parameter(Mandatory)] [string] $Exe)
$ErrorActionPreference = 'Stop'

$folder = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$log = Join-Path $folder 'self-test.log'
# The self-test presses keys through Windows' input queue, which reach only the foreground window.
# Windows lets only the foreground process hand the foreground on, so this script, whose console
# is in front on the runner, lets the app take it.
Add-Type -Namespace Native -Name User32 -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint processId);
'@
$foreground = [Native.User32]::GetForegroundWindow()
$owner = 0
[void][Native.User32]::GetWindowThreadProcessId($foreground, [ref]$owner)
$allowed = [Native.User32]::AllowSetForegroundWindow(-1)
Write-Host ("Foreground window {0:X} belongs to process {1} ({2}); this script is {3}; allowed others to take it: {4}" -f
    $foreground.ToInt64(), $owner, (Get-Process -Id $owner -ErrorAction SilentlyContinue).ProcessName, $PID, $allowed)

$p = Start-Process -FilePath $Exe -ArgumentList '--self-test', $log -PassThru -Wait
if ($null -eq $p) { throw "Could not start $Exe" }
if (Test-Path $log) { Get-Content $log } else { Write-Host 'The self-test wrote no log.' }
exit $p.ExitCode
