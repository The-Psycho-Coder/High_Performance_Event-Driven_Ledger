param(
    [int]$ConcurrentRequests = 25,
    [int]$TotalRequests = 1000,
    [string]$ServiceUrl = "http://localhost:5000"
)

if ($ConcurrentRequests -lt 1 -or $TotalRequests -lt 1) {
    throw "ConcurrentRequests and TotalRequests must both be positive."
}

Write-Host "Submitting $TotalRequests one-cent transfers ($ConcurrentRequests concurrent requests)..."
$jobs = New-Object System.Collections.Generic.List[System.Management.Automation.Job]
$results = New-Object System.Collections.Generic.List[object]
$startTime = Get-Date

for ($i = 1; $i -le $TotalRequests; $i++) {
    $jobs.Add((Start-Job -ScriptBlock {
        param($url, $requestNumber)
        $body = @{
            transactionId = "load-$requestNumber-$([guid]::NewGuid())"
            fromAccount = "alice"
            toAccount = "bob"
            amount = 0.01
        } | ConvertTo-Json

        try {
            Invoke-RestMethod -Uri "$url/api/transfers" -Method Post `
                -ContentType "application/json" -Body $body | Out-Null
            [pscustomobject]@{ Success = $true; Error = $null }
        } catch {
            [pscustomobject]@{ Success = $false; Error = $_.Exception.Message }
        }
    } -ArgumentList $ServiceUrl, $i))

    if ($jobs.Count -ge $ConcurrentRequests) {
        $completed = $jobs | Wait-Job -Any
        foreach ($result in (Receive-Job -Job $completed)) { $results.Add($result) }
        Remove-Job -Job $completed
        [void]$jobs.Remove($completed)
    }
}

foreach ($job in $jobs) {
    Wait-Job -Job $job | Out-Null
    foreach ($result in (Receive-Job -Job $job)) { $results.Add($result) }
    Remove-Job -Job $job
}

$duration = ((Get-Date) - $startTime).TotalSeconds
$successCount = @($results | Where-Object Success).Count
$failureCount = $results.Count - $successCount
Write-Host "`nCompleted in $([math]::Round($duration, 2)) seconds."
Write-Host "Successful: $successCount | Failed: $failureCount | Throughput: $([math]::Round($successCount / $duration, 2)) requests/sec"
if ($failureCount -gt 0) {
    $results | Where-Object { -not $_.Success } | Select-Object -First 5 | ForEach-Object { Write-Host "  $($_.Error)" -ForegroundColor Red }
    exit 1
}
