# Runs markdowny's built-in UI self-test against a published build: starts the real app, exercises
# files, editing, outline and preview, prints the log, and exits with the app's exit code.
param([Parameter(Mandatory)] [string] $Exe)
$ErrorActionPreference = 'Stop'

$folder = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$log = Join-Path $folder 'self-test.log'
$p = Start-Process -FilePath $Exe -ArgumentList '--self-test', $log -PassThru -Wait
if ($null -eq $p) { throw "Could not start $Exe" }
if (Test-Path $log) { Get-Content $log } else { Write-Host 'The self-test wrote no log.' }
exit $p.ExitCode
