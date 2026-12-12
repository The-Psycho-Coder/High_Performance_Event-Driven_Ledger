param(
    [string]$ServiceUrl = "http://localhost:5000",
    [string[]]$AccountIds = @("demo-savings", "demo-expenses")
)

$ErrorActionPreference = "Stop"
$accounts = Invoke-RestMethod -Uri "$ServiceUrl/api/overview"
$existingIds = @($accounts.accounts | ForEach-Object { $_.accountId })

foreach ($accountId in $AccountIds) {
    if ($existingIds -contains $accountId) {
        Write-Host "Account '$accountId' already exists."
        continue
    }

    $body = @{ accountId = $accountId } | ConvertTo-Json
    Invoke-RestMethod -Uri "$ServiceUrl/api/accounts" -Method Post `
        -ContentType "application/json" -Body $body | Out-Null
    Write-Host "Created zero-balance account '$accountId'."
}
