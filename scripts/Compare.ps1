param([Parameter(Mandatory)] [string] $Baseline, [Parameter(Mandatory)] [string] $Candidate)
$ErrorActionPreference='Stop'
$a=Get-Content -Raw -LiteralPath $Baseline | ConvertFrom-Json
$b=Get-Content -Raw -LiteralPath $Candidate | ConvertFrom-Json
if ($a.scenario -ne $b.scenario -or $a.profile -ne $b.profile -or $a.image -ne $b.image) { throw 'Compare the same scenario, profile and image.' }
foreach ($metric in 'startupMs','bootMs','cpuPercent','avgWorkingSetMiB','peakWorkingSetMiB','avgPrivateCommitMiB','readBytes','writeBytes') {
    if ($null -ne $a.$metric -and $null -ne $b.$metric) {
        [pscustomobject]@{Metric=$metric; Baseline=$a.$metric; Candidate=$b.$metric; Delta=[math]::Round($b.$metric-$a.$metric,3)}
    }
}
