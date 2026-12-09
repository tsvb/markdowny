# Runs markdowny's built-in UI self-test against a published build: starts the real app, exercises
# files, editing, outline and preview, prints the log, and exits with the app's exit code.
# A run that takes longer than -TimeoutMinutes is stopped and fails. The log is written as checks
# pass, so a hang or crash still shows how far it got, followed by any crash log.
param(
    [Parameter(Mandatory)] [string] $Exe,
    [int] $TimeoutMinutes = 15
)
$ErrorActionPreference = 'Stop'

$folder = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$log = Join-Path $folder 'self-test.log'
$crashLog = "$log.crash.log"
Remove-Item -LiteralPath $log, $crashLog -ErrorAction SilentlyContinue

$p = Start-Process -FilePath $Exe -ArgumentList '--self-test', $log -PassThru
if ($null -eq $p) { throw "Could not start $Exe" }
# Without -Wait, PowerShell only keeps the exit code if the process handle is opened while it runs.
$null = $p.Handle

if ($p.WaitForExit($TimeoutMinutes * 60 * 1000)) {
    $exitCode = $p.ExitCode
} else {
    Write-Host "::error::The self-test didn't finish within $TimeoutMinutes minutes and was stopped."
    # Ends the app and the WebView2 processes it started.
    & taskkill.exe /PID $p.Id /T /F | Out-Host
    $exitCode = 1
}

if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log } else { Write-Host 'The self-test wrote no log.' }
if (Test-Path -LiteralPath $crashLog) {
    Write-Host '--- crash.log ---'
    Get-Content -LiteralPath $crashLog
}
exit $exitCode
