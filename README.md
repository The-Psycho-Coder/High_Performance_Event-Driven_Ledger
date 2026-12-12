# Event-driven ledger

A runnable .NET 8 ledger demo built around an **ACID write path**, a **transactional outbox**, and **Kafka-backed projections**. It includes a small operations dashboard, a REST API, and the original gRPC API.

> This repository is a development/reference implementation, not a production banking system. The included Docker topology is single-node, has no authentication or TLS, and has not been performance-benchmarked.

## What changed in the design

SQL Server is the authority for account balances and the immutable transaction journal. Each transfer commits its debit, credit, account balance updates, idempotency record, and outbox event in one database transaction. A background relay publishes committed outbox records to Kafka; a separate worker updates an idempotent balance projection. Redis was removed: a second balance authority would add consistency and recovery problems without being necessary for this project.

This removes the old failure window where balances could change in Redis but the matching Kafka event could be lost. Delivery to Kafka is **at least once**, not exactly once; the consumer's event key makes projection updates idempotent.

## Start locally (Windows / PowerShell)

Requirements: Docker Desktop with Compose, and a .NET 8 SDK. The repository's `global.json` rolls forward to a compatible newer SDK if .NET 8 is not installed.

```powershell
docker compose up -d --wait
dotnet build LedgerSystem.sln
```

In separate terminals, start the projector and API:

```powershell
dotnet run --project src\Ledger.Worker
```

```powershell
dotnet run --project src\Ledger.Engine
```

Open **http://localhost:5000**. On its first start, the engine creates `LedgerDb`, applies the embedded schema, and seeds `alice` ($10,000), `bob` ($5,000), and `charlie` ($2,500). Accounts created in the UI start at zero. Schema setup requires a SQL login with permission to create the configured database.

The local Compose stack exposes Kafka on `localhost:9092` and SQL Server on `localhost:1433`. Its development SQL password is `LedgerDev!2026Strong`; override `MSSQL_SA_PASSWORD` before starting Compose if needed. If you change it after the SQL data volume has already been created, update the SQL login in that volume or recreate the volume (which deletes local database data).

If you override the password, set the API and worker connection string in each terminal before running them:

```powershell
$env:ConnectionStrings__DefaultConnection = "Server=localhost,1433;Database=LedgerDb;User Id=sa;Password=<your-password>;TrustServerCertificate=True;Encrypt=True;"
```

Stop the infrastructure with `docker compose down`. To also discard the local SQL database, explicitly remove the `sqlserver-data` volume.

## API

### Transfer

```powershell
$transfer = @{
  transactionId = [guid]::NewGuid().ToString()
  fromAccount = "alice"
  toAccount = "bob"
  amount = 25.50
} | ConvertTo-Json

Invoke-RestMethod http://localhost:5000/api/transfers -Method Post `
  -ContentType "application/json" -Body $transfer
```

Amounts are decimals with at most two fractional digits. IDs accept ASCII letters, numbers, `.`, `_`, `:`, and `-`; `system:` account IDs are reserved. Reusing an idempotency key and the same transfer returns the original result; reusing it for different details returns a conflict. An account must exist and have enough funds. `GET /api/overview` returns authoritative and projected account balances, the latest 50 transfers, and outbox/projection lag. The gRPC `GetBalance` method reads the authoritative balance. `POST /api/accounts` with `{"accountId":"savings"}` creates a zero-balance account. `/health` checks the database pipeline counters.

The gRPC service is available at `http://localhost:5001` (cleartext HTTP/2). Its methods and protobuf messages are in [ledger.proto](src/Ledger.Engine/Protos/ledger.proto). Run the executable sample with `dotnet run --project examples\Ledger.Client.csproj`.

## Architecture

```text
Dashboard / REST / gRPC
          |
          v
Ledger.Engine ------ SQL Server
                       |  one transaction:
                       |  balances + journal + outbox
                       |
                       v
               Outbox dispatcher
                       |
                       v
                    Kafka
                       |
                       v
                 Ledger.Worker
                       |
                       v
          Idempotent SQL read projection
```

More detail, consistency boundaries, and failure handling are in [ARCHITECTURE.md](ARCHITECTURE.md). Setup shortcuts are in [QUICKSTART.md](QUICKSTART.md).

## Repository layout

```text
src/
  Ledger.Core/         Shared ledger records and event contract
  Ledger.Persistence/  SQL schema, ACID transfer store, outbox, projection writes
  Ledger.Engine/       REST + gRPC API, static dashboard, Kafka outbox relay
  Ledger.Worker/       Kafka consumer and idempotent projection worker
scripts/               Local setup, account helper, and verification scripts
examples/              gRPC client and PowerShell load test
```

## Configuration

| Setting | Default | Description |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | SQL Server on `localhost:1433`, `LedgerDb` | Database connection; set with `ConnectionStrings__DefaultConnection` |
| `Kafka:BootstrapServers` | `localhost:9092` | Kafka broker list |
| `Kafka:Topic` | `ledger.transactions` | Outbox event topic |
| `Kafka:ConsumerGroup` | `ledger-balance-projections` | Worker consumer group |
| `Ports:Http` / `Ports:Grpc` | `5000` / `5001` | HTTP/1 dashboard/API and cleartext HTTP/2 gRPC listener |

Change development credentials and add authentication, TLS, backups, retention policies, and replicated infrastructure before exposing the service to untrusted networks.
