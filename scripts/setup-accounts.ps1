# PowerShell script to initialize account balances in Redis
# This is useful for testing and development

param(
    [string]$RedisHost = "localhost",
    [int]$RedisPort = 6379
)

# Install StackExchange.Redis if not already available
# You can also use redis-cli directly: redis-cli SET account:alice 1000000

Write-Host "Setting up initial account balances in Redis..."
Write-Host "Redis: $RedisHost:$RedisPort"

# Example: Set up some test accounts with initial balances
# Using redis-cli commands (requires redis-cli to be installed)

$accounts = @(
    @{ Id = "alice"; Balance = 10000.00 },
    @{ Id = "bob"; Balance = 5000.00 },
    @{ Id = "charlie"; Balance = 7500.00 },
    @{ Id = "diana"; Balance = 3000.00 }
)

foreach ($account in $accounts) {
    $balanceCents = [math]::Floor($account.Balance * 100)
    $command = "redis-cli -h $RedisHost -p $RedisPort SET account:$($account.Id) $balanceCents"
    Write-Host "Setting account:$($account.Id) = $($account.Balance) ($balanceCents cents)"
    Invoke-Expression $command
}

Write-Host "`nAccount setup complete!"
Write-Host "You can verify balances using: redis-cli GET account:alice"

