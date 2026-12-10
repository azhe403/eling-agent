<#
.SYNOPSIS
Samples every running eling-backend process and reports the GC health
numbers that decide whether Workstation GC is still the right choice.

.DESCRIPTION
Workstation GC trades collection parallelism for a much smaller heap. If that
trade stops paying off, the first signs are a rising share of time spent in
GC, thread-pool queueing, and a committed heap that keeps climbing. This
script attaches dotnet-counters for a few seconds per process (read-only, no
restart) and prints one row per process with a verdict.

Thresholds come from the 2026-12-10 measurements in this repo:
  - pause share above 10% of wall time  -> consider Server GC again
  - committed GC heap above 200 MB      -> the heap is growing, inspect it
  - event-carry on: a Workstation process sits near 16-60 MB committed.

.PARAMETER Seconds
Sample window per process. Default 8.

.EXAMPLE
pwsh scripts/gc-health.ps1
#>
param([int]$Seconds = 8)

$ErrorActionPreference = 'Stop'
$temp = Join-Path ([IO.Path]::GetTempPath()) ("eling-gc-health-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null

try
{
    $processes = Get-Process -Name eling-backend -ErrorAction SilentlyContinue
    if (-not $processes)
    {
        Write-Output 'No eling-backend process is running.'
        return
    }

    $rows = foreach ($p in $processes)
    {
        $csv = Join-Path $temp "counters-$($p.Id).csv"
        dotnet-counters collect -p $p.Id --counters System.Runtime --format csv `
            --output $csv --duration ([TimeSpan]::FromSeconds($Seconds)) 2>&1 | Out-Null
        if (-not (Test-Path $csv)) { continue }

        # Gauges keep their last sample; rate counters accumulate over the window.
        $last = @{}
        $sum = @{}
        foreach ($r in Import-Csv $csv)
        {
            $name = $r.'Counter Name'
            $value = [double]$r.'Mean/Increment'
            $last[$name] = $value
            $sum[$name] = ($sum[$name] ?? 0) + $value
        }

        $pauseShare = [math]::Round(100 * $sum['dotnet.gc.pause.time (s / 1 sec)'] / $Seconds, 1)
        $committedMb = [math]::Round($last['dotnet.gc.last_collection.memory.committed_size (By)'] / 1MB, 1)
        $workingMb = [math]::Round($last['dotnet.process.memory.working_set (By)'] / 1MB, 1)
        $gen2Mb = [math]::Round($last['dotnet.gc.last_collection.heap.size (By)[gc.heap.generation=gen2]'] / 1MB, 1)
        $allocRate = [math]::Round($last['dotnet.gc.heap.total_allocated (By / 1 sec)'] / 1MB, 1)
        $queue = $last['dotnet.thread_pool.queue.length ({work_item} / 1 sec)']

        $verdict =
            if ($pauseShare -gt 10) { 'SLOW? pause share high - consider Server GC' }
            elseif ($committedMb -gt 200) { 'GROWING? committed heap high - inspect' }
            elseif ($queue -gt 5) { 'BUSY? thread-pool queue backed up' }
            else { 'OK' }

        [pscustomobject]@{
            Pid           = $p.Id
            Started       = $p.StartTime.ToString('MM-dd HH:mm')
            WorkingSetMB  = $workingMb
            CommittedMB   = $committedMb
            Gen2MB        = $gen2Mb
            AllocMBps     = $allocRate
            PauseSharePct = $pauseShare
            Verdict       = $verdict
        }
    }

    $rows | Format-Table -AutoSize | Out-String -Width 200
}
finally
{
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}
