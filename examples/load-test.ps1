# PowerShell script for load testing the ledger system
# This script sends multiple concurrent requests to test throughput

param(
    [int]$ConcurrentRequests = 100,
    [int]$TotalRequests = 1000,
    [string]$ServiceUrl = "http://localhost:5000"
)

Write-Host "Starting load test..."
Write-Host "Concurrent Requests: $ConcurrentRequests"
Write-Host "Total Requests: $TotalRequests"
Write-Host "Service URL: $ServiceUrl"

$jobs = @()
$startTime = Get-Date

for ($i = 1; $i -le $TotalRequests; $i++) {
    $job = Start-Job -ScriptBlock {
        param($url, $requestNum)
        
        $body = @{
            transaction_id = "tx-$requestNum-$(Get-Random)"
            from_account = "account-$((Get-Random) % 10)"
            to_account = "account-$((Get-Random) % 10 + 10)"
            amount = (Get-Random -Minimum 1 -Maximum 1000) / 100.0
        } | ConvertTo-Json
        
        try {
            $response = Invoke-WebRequest -Uri "$url/SubmitTransaction" -Method POST -Body $body -ContentType "application/json" -UseBasicParsing
            return @{ Success = $true; StatusCode = $response.StatusCode }
        } catch {
            return @{ Success = $false; Error = $_.Exception.Message }
        }
    } -ArgumentList $ServiceUrl, $i
    
    $jobs += $job
    
    # Limit concurrent jobs
    if ($jobs.Count -ge $ConcurrentRequests) {
        $completed = $jobs | Wait-Job -Any
        $jobs = $jobs | Where-Object { $_.Id -ne $completed.Id }
        Receive-Job $completed
        Remove-Job $completed
    }
}

# Wait for remaining jobs
$results = $jobs | Wait-Job | Receive-Job
$jobs | Remove-Job

$endTime = Get-Date
$duration = ($endTime - $startTime).TotalSeconds
$successCount = ($results | Where-Object { $_.Success }).Count
$failureCount = ($results | Where-Object { -not $_.Success }).Count

Write-Host "`nLoad Test Results:"
Write-Host "Total Time: $duration seconds"
Write-Host "Successful Requests: $successCount"
Write-Host "Failed Requests: $failureCount"
Write-Host "Requests per Second: $([math]::Round($TotalRequests / $duration, 2))"

