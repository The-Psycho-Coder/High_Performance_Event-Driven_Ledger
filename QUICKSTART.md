# Quick start

## Prerequisites

- Docker Desktop with Docker Compose
- .NET 8 SDK (a compatible newer SDK can be selected by `global.json`)
- PowerShell

## Run the ledger

```powershell
docker compose up -d --wait
dotnet build LedgerSystem.sln
```

Run the API and Kafka projector in separate PowerShell terminals:

```powershell
dotnet run --project src\Ledger.Worker
```

```powershell
dotnet run --project src\Ledger.Engine
```

Browse to **http://localhost:5000**. The first engine/worker start creates the SQL database, applies the schema, and bootstraps `alice`, `bob`, and `charlie`. The HTTP/2 gRPC endpoint listens on **http://localhost:5001**.

## Try a transfer

Use the dashboard, or run:

```powershell
$request = @{
  transactionId = [guid]::NewGuid().ToString()
  fromAccount = "alice"
  toAccount = "bob"
  amount = 10.25
} | ConvertTo-Json

Invoke-RestMethod http://localhost:5000/api/transfers -Method Post `
  -ContentType "application/json" -Body $request
Invoke-RestMethod http://localhost:5000/api/overview
```

Expect the authoritative balances and transaction list to update immediately. The Kafka outbox and projection counters may take a moment to reach zero.

## Helpers

- `.\scripts\run-all.ps1`: start infrastructure and build the solution.
- `.\scripts\verify-setup.ps1`: check SDK, containers, and API health.
- `.\scripts\setup-accounts.ps1`: create extra zero-balance accounts.
- `.\scripts\smoke-test.ps1`: verify transfer atomicity, idempotency, conflict handling, and projection catch-up.
- `.\examples\load-test.ps1 -TotalRequests 1000 -ConcurrentRequests 25`: submit small transfers between the seeded accounts.

Stop containers with `docker compose down`. Local SQL data is retained in the named volume.
