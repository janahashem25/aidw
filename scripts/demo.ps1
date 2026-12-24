# Runs one task through the whole Phase 1 workflow against a local Api and Worker.
# Requires: Api on http://localhost:5080 (Development) and the Worker running.
# Usage:  powershell -ExecutionPolicy Bypass -File scripts\demo.ps1

$ErrorActionPreference = 'Stop'
$base = 'http://localhost:5080'
$session = New-Object Microsoft.PowerShell.Commands.WebRequestSession

function Api($method, $path, $body = $null, $headers = @{}) {
    $params = @{ Uri = "$base$path"; Method = $method; WebSession = $session; Headers = $headers; ContentType = 'application/json' }
    if ($null -ne $body) { $params.Body = ($body | ConvertTo-Json -Depth 10) }
    Invoke-RestMethod @params
}

Write-Host "1. Signing in as a local Admin (dev login)..."
Api Post '/auth/dev-login' @{ login = 'dev' } | Out-Null

$key = 'demo-' + (Get-Random -Minimum 1000 -Maximum 99999)
Write-Host "2. Creating project '$key'..."
$project = Api Post '/api/projects' @{ key = $key; name = "Demo $key" }
$projectId = $project.projectId

Write-Host "3. Connecting a repository (recorded only; GitHub checks arrive in Phase 2)..."
Api Post "/api/projects/$projectId/repository" @{
    installationId = 1; gitHubRepositoryId = (Get-Random -Minimum 100000 -Maximum 999999999)
    owner = 'example'; name = "app-$key"; defaultBranch = 'main'; isBenchmarkFixture = $false
} | Out-Null

Write-Host "4. Creating a task..."
$task = Api Post "/api/projects/$projectId/tasks" @{ request = 'Add a discount field to orders' } @{ 'Idempotency-Key' = [guid]::NewGuid().ToString() }
$taskId = $task.id

$deadline = (Get-Date).AddMinutes(3)
while ($true) {
    Start-Sleep -Seconds 1
    $task = Api Get "/api/projects/$projectId/tasks/$taskId"
    Write-Host ("   state: {0,-22} attempt {1}/{2}  tokens {3}  cost `${4}" -f $task.state, $task.attempt, $task.maxAttempts, $task.budget.tokensUsed, $task.budget.costUsedUsd)

    if ($task.pendingApproval) {
        $gate = $task.pendingApproval.gate
        Write-Host "   -> approving $gate (hash $($task.pendingApproval.artifactHash.Substring(0, 12))...)"
        Api Post "/api/projects/$projectId/tasks/$taskId/approvals" @{
            gate = $gate; artifactHash = $task.pendingApproval.artifactHash; decision = 'Approve'; migrationReviewed = $true
        } @{ 'Idempotency-Key' = [guid]::NewGuid().ToString() } | Out-Null
        continue
    }
    if ($task.state -in @('Completed', 'Failed', 'Cancelled', 'RolledBack')) { break }
    if ((Get-Date) -gt $deadline) { throw "Task did not finish in 3 minutes. Is the Worker running?" }
}

Write-Host ""
Write-Host "5. Final state: $($task.state) $(if ($task.endReason -ne 'None') { "($($task.endReason))" })  branch: $($task.branch)"
$usage = Api Get "/api/projects/$projectId/usage"
Write-Host "   Project usage this month: $($usage.tokensIn + $usage.tokensOut) tokens, `$$($usage.costUsd) of `$$($usage.monthlyBudgetUsd)"
$audit = Api Get "/api/projects/$projectId/audit?take=200"
Write-Host "   Audit events: $($audit.events.Count), hash chain verified: $($audit.chainVerified)"
Write-Host ""
Write-Host "Timeline:"
# Windows PowerShell 5.1 passes a JSON array down a pipeline as one object, so loop with foreach instead.
$timeline = Api Get "/api/projects/$projectId/tasks/$taskId/timeline"
foreach ($e in $timeline) {
    $d = $e.data
    $at = ([datetime]$e.at).ToLocalTime().ToString('HH:mm:ss')
    switch ($e.kind) {
        'Transition' { Write-Host ("   {0}  {1,-22} -> {2,-22} ({3})" -f $at, $d.from, $d.to, $d.trigger) }
        'AgentRun'   { Write-Host ("   {0}  agent {1,-9} tokens {2}+{3}" -f $at, $d.agent, $d.tokensIn, $d.tokensOut) }
        'Approval'   { Write-Host ("   {0}  approval {1} {2}" -f $at, $d.gate, $d.decision) }
        'SandboxRun' { Write-Host ("   {0}  sandbox {1} exit {2}" -f $at, $d.runKind, $d.exitCode) }
    }
}
