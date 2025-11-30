# PowerShell script to verify the setup is correct

Write-Host "Verifying High-Performance Event-Driven Ledger Setup" -ForegroundColor Cyan
Write-Host "====================================================`n" -ForegroundColor Cyan

$allGood = $true

# Check Docker
Write-Host "1. Checking Docker..." -ForegroundColor Yellow
try {
    docker --version | Out-Null
    Write-Host "   ✓ Docker is installed" -ForegroundColor Green
} catch {
    Write-Host "   ✗ Docker is not installed or not in PATH" -ForegroundColor Red
    $allGood = $false
}

# Check .NET SDK
Write-Host "2. Checking .NET SDK..." -ForegroundColor Yellow
try {
    $dotnetVersion = dotnet --version
    Write-Host "   ✓ .NET SDK $dotnetVersion is installed" -ForegroundColor Green
} catch {
    Write-Host "   ✗ .NET SDK is not installed or not in PATH" -ForegroundColor Red
    $allGood = $false
}

# Check Docker containers
Write-Host "3. Checking Docker containers..." -ForegroundColor Yellow
$containers = @("ledger-redis", "ledger-kafka", "ledger-zookeeper", "ledger-sqlserver")
foreach ($container in $containers) {
    $running = docker ps --filter "name=$container" --format "{{.Names}}" | Select-String $container
    if ($running) {
        Write-Host "   ✓ $container is running" -ForegroundColor Green
    } else {
        Write-Host "   ✗ $container is not running" -ForegroundColor Red
        $allGood = $false
    }
}

# Check Redis connection
Write-Host "4. Checking Redis connection..." -ForegroundColor Yellow
try {
    $redisTest = docker exec ledger-redis redis-cli PING 2>&1
    if ($redisTest -match "PONG") {
        Write-Host "   ✓ Redis is accessible" -ForegroundColor Green
    } else {
        Write-Host "   ✗ Redis is not responding" -ForegroundColor Red
        $allGood = $false
    }
} catch {
    Write-Host "   ✗ Cannot connect to Redis" -ForegroundColor Red
    $allGood = $false
}

# Check Kafka
Write-Host "5. Checking Kafka..." -ForegroundColor Yellow
try {
    $kafkaTest = docker exec ledger-kafka kafka-broker-api-versions --bootstrap-server localhost:9092 2>&1
    if ($LASTEXITCODE -eq 0) {
        Write-Host "   ✓ Kafka is accessible" -ForegroundColor Green
    } else {
        Write-Host "   ✗ Kafka is not responding" -ForegroundColor Red
        $allGood = $false
    }
} catch {
    Write-Host "   ✗ Cannot connect to Kafka" -ForegroundColor Red
    $allGood = $false
}

# Check SQL Server
Write-Host "6. Checking SQL Server..." -ForegroundColor Yellow
try {
    $sqlTest = docker exec ledger-sqlserver /opt/mssql-tools/bin/sqlcmd -S localhost -U sa -P "YourStrong!Password123" -Q "SELECT 1" 2>&1
    if ($LASTEXITCODE -eq 0) {
        Write-Host "   ✓ SQL Server is accessible" -ForegroundColor Green
    } else {
        Write-Host "   ✗ SQL Server is not responding" -ForegroundColor Red
        $allGood = $false
    }
} catch {
    Write-Host "   ✗ Cannot connect to SQL Server" -ForegroundColor Red
    $allGood = $false
}

# Check project files
Write-Host "7. Checking project files..." -ForegroundColor Yellow
$projects = @(
    "src\Ledger.Core\Ledger.Core.csproj",
    "src\Ledger.Engine\Ledger.Engine.csproj",
    "src\Ledger.Worker\Ledger.Worker.csproj"
)
foreach ($project in $projects) {
    if (Test-Path $project) {
        Write-Host "   ✓ $project exists" -ForegroundColor Green
    } else {
        Write-Host "   ✗ $project is missing" -ForegroundColor Red
        $allGood = $false
    }
}

Write-Host "`n" -NoNewline
if ($allGood) {
    Write-Host "✓ All checks passed! Setup is correct." -ForegroundColor Green
} else {
    Write-Host "✗ Some checks failed. Please fix the issues above." -ForegroundColor Red
    exit 1
}

