# Quick Start Guide

Get the High-Performance Event-Driven Ledger System running in 5 minutes!

## Prerequisites Check

Run the verification script:
```powershell
.\scripts\verify-setup.ps1
```

## Step 1: Start Infrastructure (2 minutes)

```bash
docker-compose up -d
```

Wait for all services to be healthy:
```bash
docker-compose ps
```

All services should show "healthy" status.

## Step 2: Build Solution (1 minute)

```bash
dotnet restore
dotnet build
```

## Step 3: Initialize Test Accounts (30 seconds)

```powershell
.\scripts\setup-accounts.ps1
```

Or manually:
```bash
docker exec -it ledger-redis redis-cli SET account:alice 1000000
docker exec -it ledger-redis redis-cli SET account:bob 500000
```

## Step 4: Run Services (2 terminals)

**Terminal 1 - Ledger Engine:**
```bash
cd src\Ledger.Engine
dotnet run
```

**Terminal 2 - Ledger Worker:**
```bash
cd src\Ledger.Worker
dotnet run
```

## Step 5: Test It!

### Option A: Using grpcurl (Recommended)

Install grpcurl: https://github.com/fullstorydev/grpcurl

```bash
# Submit a transaction
grpcurl -plaintext -d '{
  "transaction_id": "test-001",
  "from_account": "alice",
  "to_account": "bob",
  "amount": 100.00
}' localhost:5000 ledger.LedgerPayment/SubmitTransaction

# Check balance
grpcurl -plaintext -d '{"account_id": "alice"}' \
  localhost:5000 ledger.LedgerPayment/GetBalance
```

### Option B: Using the Example Client

Create a simple C# console app and use the code from `examples/grpc-client-example.cs`.

### Option C: Verify in SQL Server

```bash
docker exec -it ledger-sqlserver /opt/mssql-tools/bin/sqlcmd \
  -S localhost -U sa -P "YourStrong!Password123" \
  -Q "SELECT * FROM LedgerDb.dbo.Ledger ORDER BY Date DESC"
```

## Expected Results

1. **Transaction succeeds** → Response: `{"success": true, "message": "Transaction accepted"}`
2. **Balance updated in Redis** → Check: `docker exec ledger-redis redis-cli GET account:alice`
3. **Event in Kafka** → Check: `docker exec ledger-kafka kafka-console-consumer --bootstrap-server localhost:9092 --topic transactions-topic --from-beginning`
4. **Record in SQL Server** → Query the Ledger table (see Option C above)

## Troubleshooting

### Services won't start?
```bash
docker-compose down
docker-compose up -d
```

### Can't connect to Redis?
```bash
docker exec ledger-redis redis-cli PING
# Should return: PONG
```

### Kafka not working?
```bash
docker logs ledger-kafka
```

### SQL Server connection issues?
```bash
docker logs ledger-sqlserver
```

## Next Steps

- Read the full [README.md](README.md) for detailed documentation
- Check [ARCHITECTURE.md](ARCHITECTURE.md) for system design details
- Run load tests: `.\examples\load-test.ps1`

## Performance Expectations

- **Latency**: 5-10ms per transaction (P50)
- **Throughput**: 2,500+ TPS
- **Consistency**: Immediate (Redis), Eventual (SQL Server, ~100-500ms lag)

---

**Happy Ledger Building! 🚀**

