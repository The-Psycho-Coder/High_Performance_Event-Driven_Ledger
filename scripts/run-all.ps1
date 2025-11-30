# PowerShell script to build and run all services
# This script helps with local development

Write-Host "High-Performance Event-Driven Ledger System" -ForegroundColor Cyan
Write-Host "============================================`n" -ForegroundColor Cyan

# Check if Docker is running
Write-Host "Checking Docker..." -ForegroundColor Yellow
try {
    docker ps | Out-Null
    Write-Host "✓ Docker is running`n" -ForegroundColor Green
} catch {
    Write-Host "✗ Docker is not running. Please start Docker Desktop." -ForegroundColor Red
    exit 1
}

# Check if infrastructure is running
Write-Host "Checking infrastructure..." -ForegroundColor Yellow
$redisRunning = docker ps --filter "name=ledger-redis" --format "{{.Names}}" | Select-String "ledger-redis"
$kafkaRunning = docker ps --filter "name=ledger-kafka" --format "{{.Names}}" | Select-String "ledger-kafka"
$sqlRunning = docker ps --filter "name=ledger-sqlserver" --format "{{.Names}}" | Select-String "ledger-sqlserver"

if (-not $redisRunning -or -not $kafkaRunning -or -not $sqlRunning) {
    Write-Host "Starting infrastructure with docker-compose..." -ForegroundColor Yellow
    docker-compose up -d
    Write-Host "Waiting for services to be healthy..." -ForegroundColor Yellow
    Start-Sleep -Seconds 10
} else {
    Write-Host "✓ Infrastructure is running`n" -ForegroundColor Green
}

# Build solution
Write-Host "Building solution..." -ForegroundColor Yellow
dotnet build LedgerSystem.sln
if ($LASTEXITCODE -ne 0) {
    Write-Host "✗ Build failed" -ForegroundColor Red
    exit 1
}
Write-Host "✓ Build successful`n" -ForegroundColor Green

Write-Host "Services are ready to run!" -ForegroundColor Green
Write-Host "`nTo run the services, open separate terminals:" -ForegroundColor Cyan
Write-Host "  Terminal 1: cd src\Ledger.Engine && dotnet run" -ForegroundColor White
Write-Host "  Terminal 2: cd src\Ledger.Worker && dotnet run" -ForegroundColor White
Write-Host "`nOr use your IDE to run both projects simultaneously." -ForegroundColor Cyan

