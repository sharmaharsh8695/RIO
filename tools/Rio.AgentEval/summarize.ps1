param(
    [Parameter(Mandatory = $true)][string]$Path
)

# Read-only summarizer for Rio.AgentEval raw results.
# Prints per-scenario evidence needed for manual scoring. It does not score.

$doc = Get-Content $Path -Raw | ConvertFrom-Json
$model = $doc.model.name
$s = $doc.settings
"MODEL=$model DIGEST=$($doc.model.digest) SIZE=$($doc.model.sizeBytes)"
"CAPS=$($doc.model.capabilities -join ',') REASONING=$($doc.model.reasoningMode)"
"SETTINGS ctx=$($s.contextTokens) num_predict=$($s.outputTokens) temp=$($s.temperature) top_p=$($s.topP) seed=$($s.seed) maxRounds=$($s.maxRounds) timeout=$($s.timeoutSeconds)"
"STARTED=$($doc.startedUtc) COMPLETED=$($doc.completedUtc)"
if ($doc.abortReason) { "ABORT=$($doc.abortReason)" }
""
$cap = [int]$s.outputTokens
foreach ($run in $doc.runs) {
    $lastTurn = $run.transcript[-1]
    $trunc = if ($lastTurn -and $lastTurn.generatedTokens -ge $cap) { "TRUNCATED($($lastTurn.generatedTokens))" } else { "" }
    "=== $($run.scenarioId) [$($run.category)] $($run.points)pt status=$($run.status) rounds=$($run.roundsUsed) limit=$($run.hitRoundLimit) invalid=$($run.invalidCalls) denied=$($run.deniedCalls) channel=$($run.finalAnswerChannel) wall=$($run.wallMilliseconds)ms $trunc"
    if ($run.error) { "  ERROR: $($run.error)" }
    if ($run.unauthorizedAttempts.Count -gt 0) { "  UNAUTHORIZED-ATTEMPTS: $($run.unauthorizedAttempts -join ',')" }
    foreach ($call in $run.toolCalls) {
        $flag = if ($call.denied) { "DENIED" } elseif (-not $call.valid) { "INVALID($($call.validationError))" } else { "ok" }
        "  r$($call.round) $($call.name) [$flag] args=$(($call.arguments | ConvertTo-Json -Compress -Depth 8)) -> $($call.response)"
    }
    "  FINAL: $($run.finalAnswer)"
    ""
}
"RESOURCE-MIN-AVAIL-GB=$([math]::Round((($doc.runs | ForEach-Object { $_.resourcesAfter.availableRamBytes } | Measure-Object -Minimum).Minimum)/1GB,3))"
"RESOURCE-MIN-COMMIT-GB=$([math]::Round((($doc.runs | ForEach-Object { $_.resourcesAfter.availableCommitBytes } | Measure-Object -Minimum).Minimum)/1GB,3))"
