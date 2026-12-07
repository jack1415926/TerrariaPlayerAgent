param([string]$Goal, [string]$GoalFile, [int]$MaxTurns = 0, [switch]$CheckApi, [switch]$Stop, [switch]$HostMode, [int]$MaxGoals = 0, [switch]$Probe, [string]$AgentMode, [switch]$Background)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$environmentFile = Join-Path $projectRoot '.env'
if (Test-Path -LiteralPath $environmentFile) {
    foreach ($line in Get-Content -LiteralPath $environmentFile) {
        if ($line -match '^\s*(TPA_[A-Z0-9_]+)=(.*)$') {
            $name, $value = $Matches[1], $Matches[2].Trim()
            if (-not [Environment]::GetEnvironmentVariable($name, 'Process')) {
                [Environment]::SetEnvironmentVariable($name, $value, 'Process')
            }
        }
    }
}
$env:PYTHONIOENCODING = 'utf-8'
$agentArguments = @('-u', (Join-Path $projectRoot 'agent/run.py'))
if ($CheckApi) { $agentArguments += '--check-api' }
if ($Stop) { $agentArguments += '--stop' }
if ($HostMode) { $agentArguments += '--host' }
if ($Probe) { $agentArguments += '--probe' }
if ($AgentMode) { $agentArguments += @('--agent-mode', $AgentMode) }
if ($Goal) { $agentArguments += @('--goal', $Goal) }
if ($GoalFile) { $agentArguments += @('--goal-file', $GoalFile) }
if ($MaxTurns -gt 0) { $agentArguments += @('--max-turns', $MaxTurns) }
if ($MaxGoals -gt 0) { $agentArguments += @('--max-goals', $MaxGoals) }
if ($Background) {
    if (-not $HostMode -or $CheckApi -or $Stop -or $Probe -or $Goal -or $GoalFile) {
        throw '-Background is for the multiplayer host only.'
    }
    $reportDirectory = Join-Path $projectRoot '.local\test-results'
    New-Item -ItemType Directory -Force -Path $reportDirectory | Out-Null
    $logPrefix = Join-Path $reportDirectory ('host-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    $pythonPath = Get-Command python -CommandType Application | Select-Object -First 1 -ExpandProperty Source
    # Keep the background process independent of the invoking PowerShell session.
    $agentArguments[1] = '"' + $agentArguments[1] + '"'
    $process = Start-Process -FilePath $pythonPath -ArgumentList $agentArguments -WorkingDirectory $projectRoot `
        -WindowStyle Hidden -RedirectStandardOutput "$logPrefix.stdout.log" -RedirectStandardError "$logPrefix.stderr.log" -PassThru
    if ($process.WaitForExit(1000)) { throw "Agent host exited ($($process.ExitCode)). See $logPrefix.stderr.log" }
    Write-Output "Agent host PID $($process.Id). Logs: $logPrefix.stdout.log and $logPrefix.stderr.log"
    return
}
& python @agentArguments
if ($LASTEXITCODE -ne 0) { throw "Agent exited with code $LASTEXITCODE. See the local report." }
