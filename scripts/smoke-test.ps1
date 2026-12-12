param(
    [string]$ServiceUrl = "http://localhost:5000"
)

$ErrorActionPreference = "Stop"
$before = Invoke-RestMethod -Uri "$ServiceUrl/api/overview"
$alice = $before.accounts | Where-Object accountId -eq "alice" | Select-Object -First 1
$bob = $before.accounts | Where-Object accountId -eq "bob" | Select-Object -First 1
if (-not $alice -or -not $bob) {
    throw "Seeded accounts 'alice' and 'bob' were not found."
}

$amount = 1.23
$transactionId = "smoke-$([guid]::NewGuid().ToString('N'))"
$body = @{
    transactionId = $transactionId
    fromAccount = "alice"
    toAccount = "bob"
    amount = $amount
} | ConvertTo-Json

$first = Invoke-RestMethod -Uri "$ServiceUrl/api/transfers" -Method Post `
    -ContentType "application/json" -Body $body
$duplicate = Invoke-RestMethod -Uri "$ServiceUrl/api/transfers" -Method Post `
    -ContentType "application/json" -Body $body
if (-not $first.success -or -not $duplicate.success) {
    throw "The original transfer and its idempotent retry should both succeed."
}

$conflictingBody = @{
    transactionId = $transactionId
    fromAccount = "alice"
    toAccount = "bob"
    amount = 2.34
} | ConvertTo-Json
try {
    Invoke-WebRequest -Uri "$ServiceUrl/api/transfers" -Method Post `
        -ContentType "application/json" -Body $conflictingBody -UseBasicParsing | Out-Null
    throw "Reusing an idempotency key with different transfer details should return HTTP 409."
} catch {
    $statusCode = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 }
    if ($statusCode -ne 409) { throw }
}

$insufficientBody = @{
    transactionId = "insufficient-$([guid]::NewGuid().ToString('N'))"
    fromAccount = "alice"
    toAccount = "bob"
    amount = [decimal]($alice.balance + 1)
} | ConvertTo-Json
try {
    Invoke-WebRequest -Uri "$ServiceUrl/api/transfers" -Method Post `
        -ContentType "application/json" -Body $insufficientBody -UseBasicParsing | Out-Null
    throw "A transfer above the available balance should return HTTP 409."
} catch {
    $statusCode = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 }
    if ($statusCode -ne 409) { throw }
}

$reverseBody = @{
    transactionId = "smoke-reverse-$([guid]::NewGuid().ToString('N'))"
    fromAccount = "bob"
    toAccount = "alice"
    amount = $amount
} | ConvertTo-Json
Invoke-RestMethod -Uri "$ServiceUrl/api/transfers" -Method Post `
    -ContentType "application/json" -Body $reverseBody | Out-Null

$deadline = (Get-Date).AddSeconds(20)
do {
    Start-Sleep -Milliseconds 500
    $after = Invoke-RestMethod -Uri "$ServiceUrl/api/overview"
    $updatedAlice = $after.accounts | Where-Object accountId -eq "alice" | Select-Object -First 1
    $updatedBob = $after.accounts | Where-Object accountId -eq "bob" | Select-Object -First 1
    $projectionCaughtUp = $updatedAlice.projectedBalance -eq $alice.balance `
        -and $updatedBob.projectedBalance -eq $bob.balance
} until ($projectionCaughtUp -or (Get-Date) -ge $deadline)

if ($updatedAlice.balance -ne $alice.balance -or $updatedBob.balance -ne $bob.balance) {
    throw "The smoke-test transfer and reversal did not restore the canonical balances."
}
if (-not $projectionCaughtUp) {
    throw "The Kafka projection did not catch up within 20 seconds."
}

Write-Host "PASS: transfer/reversal, idempotency, payload conflict, insufficient funds, and Kafka projection." -ForegroundColor Green
