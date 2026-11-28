
param([int]$StartupWait = 25, [int]$Samples = 12, [int]$IntervalSec = 5, [string]$Out = "perf\idle.csv")
$ErrorActionPreference = "Stop"
$exe = "E:\Programs\ClassIsland-net6-mod\ClassIsland\bin\Release\net6.0-windows\ClassIsland.exe"
Get-Process ClassIsland -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$p = Start-Process -FilePath $exe -ArgumentList "-q" -PassThru
Start-Sleep -Seconds $StartupWait
$rows = @()
$prevCpu = (Get-Process -Id $p.Id).TotalProcessorTime.TotalMilliseconds
for ($i = 0; $i -lt $Samples; $i++) {
    Start-Sleep -Seconds $IntervalSec
    $q = Get-Process -Id $p.Id -ErrorAction Stop
    $cpu = $q.TotalProcessorTime.TotalMilliseconds
    $pct = (($cpu - $prevCpu) / 1000) / $IntervalSec * 100
    $prevCpu = $cpu
    $rows += [pscustomobject]@{
        t = ($i + 1) * $IntervalSec
        cpuCorePct = [math]::Round($pct, 2)
        cpuTotalPct = [math]::Round($pct / 24, 3)
        wsMB = [math]::Round($q.WorkingSet64 / 1MB, 1)
        privateMB = [math]::Round($q.PrivateMemorySize64 / 1MB, 1)
        handles = $q.HandleCount
        threads = $q.Threads.Count
    }
}
$rows | Export-Csv -Path $Out -NoTypeInformation -Encoding utf8
$rows | Format-Table -AutoSize | Out-String -Width 120
Stop-Process -Id $p.Id -Force
