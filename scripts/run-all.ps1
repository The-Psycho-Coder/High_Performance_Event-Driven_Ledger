$ErrorActionPreference = "Stop"

Write-Host "Starting the local ledger dependencies..." -ForegroundColor Cyan
docker compose up -d --wait
if ($LASTEXITCODE -ne 0) {
    throw "Docker Compose could not start the ledger dependencies."
}

Write-Host "`nBuilding the ledger solution..." -ForegroundColor Cyan
dotnet build LedgerSystem.sln
if ($LASTEXITCODE -ne 0) {
    throw "The ledger solution did not build."
}

Write-Host "`nInfrastructure and build are ready." -ForegroundColor Green
Write-Host "Run these in separate terminals:"
Write-Host "  dotnet run --project src\Ledger.Worker"
Write-Host "  dotnet run --project src\Ledger.Engine"
Write-Host "Then open http://localhost:5000"
