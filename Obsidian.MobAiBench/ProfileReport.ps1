param(
    [Parameter(Mandatory)][string]$Trace,
    [string]$TraceEventAssembly
)

$ErrorActionPreference = 'Stop'
if (-not $TraceEventAssembly) {
    $toolRoot = Join-Path $env:USERPROFILE '.dotnet/tools/.store/dotnet-trace'
    $TraceEventAssembly = Get-ChildItem -LiteralPath $toolRoot -Recurse -Filter Microsoft.Diagnostics.Tracing.TraceEvent.dll |
        Sort-Object FullName -Descending |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $TraceEventAssembly) {
    throw 'No installed dotnet-trace reader found. Supply -TraceEventAssembly; do not install a dependency.'
}

Add-Type -Path $TraceEventAssembly
$tracePath = (Resolve-Path -LiteralPath $Trace).Path
$etlxPath = [IO.Path]::ChangeExtension($tracePath, '.etlx')
[Microsoft.Diagnostics.Tracing.Etlx.TraceLog]::CreateFromEventPipeDataFile($tracePath, $etlxPath, $null) | Out-Null
$log = [Microsoft.Diagnostics.Tracing.Etlx.TraceLog]::new($etlxPath)
try {
    $windows = [Collections.Generic.List[object]]::new()
    $start = $null
    foreach ($event in $log.Events) {
        if ($event.ProviderName -ne 'Obsidian-MobAiBench') {
            continue
        }
        if ([int]$event.ID -eq 1) {
            $start = $event.TimeStampRelativeMSec
        }
        elseif ([int]$event.ID -eq 2 -and $null -ne $start) {
            $windows.Add(@{
                Start = $start
                Stop = $event.TimeStampRelativeMSec
                Thread = $event.ThreadID
                Process = $event.ProcessID
                Samples = 0
                AiSamples = 0
            })
            $start = $null
        }
    }
    if ($windows.Count -eq 0) {
        throw 'No measured windows found. Enable the Obsidian-MobAiBench provider when collecting.'
    }

    $exclusive = @{}
    $inclusive = @{}
    $types = @{}
    $allocationSites = @{}
    $samples = 0
    $aiSamples = 0
    $allocationSamples = 0
    $sampledBytes = 0L
    $candidatePatterns = [ordered]@{
        'attribute reads (visible frames only)' = 'GetAttributeValue|AttributeCollection|AttributeInstance'
        'block state hashes (visible frames only)' = 'Obsidian\.Blocks\..*GetHashCode'
        'ground cache tuple hash (visible frames only)' = 'ValueTuple.*Double.*Boolean.*GetHashCode'
        'ground neighbour iteration' = 'WalkNodeEvaluator\+<GetNeighbors>'
        'path node classification' = 'PathTypeClassifier\.'
    }
    $candidateSamples = @{}
    foreach ($event in $log.Events) {
        $isCpu = $event.ProviderName -eq 'Microsoft-DotNETCore-SampleProfiler'
        $isAllocation = $event -is [Microsoft.Diagnostics.Tracing.Parsers.Clr.GCAllocationTickTraceData]
        if (-not ($isCpu -or $isAllocation)) {
            continue
        }
        $inWindow = $false
        foreach ($window in $windows) {
            if ($event.TimeStampRelativeMSec -ge $window.Start -and
                $event.TimeStampRelativeMSec -le $window.Stop -and
                $event.ThreadID -eq $window.Thread -and $event.ProcessID -eq $window.Process) {
                $inWindow = $true
                break
            }
        }
        if (-not $inWindow) {
            continue
        }

        $stack = [Microsoft.Diagnostics.Tracing.Etlx.TraceLogExtensions]::CallStack($event)
        $frames = [Collections.Generic.List[string]]::new()
        while ($null -ne $stack) {
            $frames.Add($stack.CodeAddress.FullMethodName)
            $stack = $stack.Caller
        }
        if ($isCpu) {
            $samples++
            $window.Samples++
            $leaf = '<unresolved>'
            if ($frames.Count -gt 0) {
                $leaf = $frames[0]
            }
            $exclusive[$leaf] = 1 + $exclusive[$leaf]
            $seen = [Collections.Generic.HashSet[string]]::new()
            $ai = $false
            foreach ($frame in $frames) {
                if ($seen.Add($frame)) {
                    $inclusive[$frame] = 1 + $inclusive[$frame]
                }
                # Attribute work below these frames belongs to AI. EntityMovement/VolumeMovement.Travel do not.
                if ($frame -match 'GoalSelector|Navigator\.|MoveControl\.|LookControl\.|PathFinder\.|WalkNodeEvaluator|RouteGoal') {
                    $ai = $true
                }
            }
            if ($ai) {
                $aiSamples++
                $window.AiSamples++
            }
            $stackText = [string]::Join('|', $frames)
            foreach ($candidate in $candidatePatterns.GetEnumerator()) {
                if ($stackText -match $candidate.Value) {
                    $candidateSamples[$candidate.Key] = 1 + $candidateSamples[$candidate.Key]
                }
            }
        }
        else {
            $allocationSamples++
            $weight = $event.AllocationAmount64
            $sampledBytes += $weight
            $types[$event.TypeName] = $weight + $types[$event.TypeName]
            $site = $frames | Where-Object { $_ -like 'Obsidian.*' } | Select-Object -First 1
            if (-not $site) {
                $site = '<unresolved/non-Obsidian>'
            }
            $allocationSites[$site] = $weight + $allocationSites[$site]
        }
    }

    Write-Output "measured_windows=$($windows.Count), main_thread_samples=$samples, core_ai_samples=$aiSamples"
    if ($samples -eq 0 -or $aiSamples -eq 0) {
        Write-Warning 'Core AI stacks were not captured; the share estimate is invalid. Collect without --cpu affinity.'
    }
    Write-Output ('core_ai_sampled_thread_share_pct={0:F2}' -f (100.0 * $aiSamples / [Math]::Max(1, $samples)))
    Write-Output 'window,thread_samples,core_ai_samples,core_ai_share_pct'
    $shares = [Collections.Generic.List[double]]::new()
    $windowIndex = 0
    foreach ($window in $windows) {
        $windowIndex++
        $share = 100.0 * $window.AiSamples / [Math]::Max(1, $window.Samples)
        $shares.Add($share)
        Write-Output ('{0},{1},{2},{3:F4}' -f $windowIndex, $window.Samples, $window.AiSamples, $share)
    }
    $meanShare = ($shares | Measure-Object -Average).Average
    $variance = 0.0
    foreach ($share in $shares) {
        $variance += ($share - $meanShare) * ($share - $meanShare)
    }
    $shareRange = $shares | Measure-Object -Minimum -Maximum
    Write-Output ('core_ai_share_mean={0:F4},sample_sd={1:F4},min={2:F4},max={3:F4}' -f $meanShare,
        [Math]::Sqrt($variance / [Math]::Max(1, $shares.Count - 1)), $shareRange.Minimum, $shareRange.Maximum)
    Write-Output "allocation_samples=$allocationSamples, sampled_allocation_bytes=$sampledBytes"
    Write-Output 'Candidate sampled stack shares (overlap; inlined methods may be absent)'
    foreach ($candidate in $candidatePatterns.Keys) {
        $count = [int]$candidateSamples[$candidate]
        Write-Output ('{0:F2}%,{1},{2}' -f (100.0 * $count / [Math]::Max(1, $samples)), $count, $candidate)
    }
    foreach ($section in @(
        @{ Name = 'Sampled thread time exclusive'; Data = $exclusive; Total = $samples },
        @{ Name = 'Sampled thread time inclusive (overlap)'; Data = $inclusive; Total = $samples },
        @{ Name = 'Sampled allocation types (estimated bytes)'; Data = $types; Total = $sampledBytes },
        @{ Name = 'Sampled allocation sites (first Obsidian frame)'; Data = $allocationSites; Total = $sampledBytes }
    )) {
        Write-Output $section.Name
        foreach ($entry in $section.Data.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 25) {
            Write-Output ('{0:F2}%,{1},{2}' -f (100.0 * $entry.Value / [Math]::Max(1.0, [double]$section.Total)),
                $entry.Value, $entry.Key)
        }
    }
}
finally {
    $log.Dispose()
}
