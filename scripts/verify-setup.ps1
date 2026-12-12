$ErrorActionPreference = "Stop"

Write-Host "Checking the local ledger prerequisites..." -ForegroundColor Cyan

$sdkVersion = [version](dotnet --version)
if ($LASTEXITCODE -ne 0 -or $sdkVersion.Major -lt 8) {
    throw ".NET SDK 8 or later is required."
}
Write-Host "  .NET SDK $sdkVersion found" -ForegroundColor Green

docker info | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "Docker Desktop is not running."
}
Write-Host "  Docker is running" -ForegroundColor Green

$services = @(docker compose ps --services)
if ($LASTEXITCODE -ne 0) {
    throw "Could not read the Compose services. Start them with docker compose up -d."
}

foreach ($container in @("ledger-kafka", "ledger-sqlserver")) {
    $health = docker inspect --format "{{.State.Health.Status}}" $container 2>$null
    if ($LASTEXITCODE -ne 0 -or $health -ne "healthy") {
        throw "$container is not healthy. Start dependencies with docker compose up -d --wait."
    }
    Write-Host "  $container is healthy" -ForegroundColor Green
}

dotnet build LedgerSystem.sln
if ($LASTEXITCODE -ne 0) {
    throw "The solution build failed. Run dotnet build LedgerSystem.sln for details."
}

Write-Host "`nSetup is ready. Start the worker and engine in separate terminals." -ForegroundColor Green
