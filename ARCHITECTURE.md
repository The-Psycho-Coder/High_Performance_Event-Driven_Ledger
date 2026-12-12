# Architecture and operating model

## Design goals

- Never acknowledge a transfer before its durable ledger write commits.
- Keep balance changes, double-entry journal rows, idempotency, and event intent atomic.
- Use Kafka to decouple downstream work, without treating a cache or broker publish as the database commit.
- Make retries safe at both the HTTP/gRPC boundary and the Kafka consumer boundary.

## Components and responsibilities

### Ledger.Engine

ASP.NET Core hosts the operations UI, JSON endpoints, and the existing gRPC service. It validates account IDs and fixed-scale amounts, then delegates to `ILedgerStore`. The UI is static and served by the API, so there is no separate node toolchain or frontend server.

### SQL Server (system of record)

`Ledger.Persistence` owns schema initialization and all SQL operations. It creates:

- `Accounts`: current canonical balances, with a non-negative constraint for customer accounts.
- `Transactions`: immutable transfer facts and the permanent idempotency key.
- `LedgerEntries`: one debit and one equal credit for every accepted transfer.
- `OutboxMessages`: the serialized domain event committed with its transfer.
- `AccountBalanceProjections` and `ProcessedEvents`: the worker-maintained read model and deduplication ledger.

The first engine or worker start creates the configured database and applies the embedded, idempotent schema. The configured login therefore needs permission to create the database on first run. The bootstrap includes demo accounts for local use.

The demo opening balances have matching debit/credit journal entries against a reserved, API-inaccessible `system:opening-equity` account. Its contra-equity balance is negative so the opening entries reconcile; customer accounts remain non-negative. New user accounts start at zero.

## Transfer transaction

1. Validate identifiers, distinct accounts, a positive amount, and a maximum of two decimal places. SQL `DECIMAL(19,2)` is used for money; no binary floating point is used in the REST write path.
2. Begin a serializable SQL transaction. Lock the idempotency key and both account rows.
3. If the key exists, return the original result only if the transfer details match; otherwise reject key reuse.
4. Verify both accounts, available funds, and destination balance limits.
5. Update both canonical balances; insert the transaction, balanced debit/credit entries, and Kafka outbox message.
6. Commit. Only after this commit is success returned.

Concurrent debits are serialized by SQL row/range locks and database constraints. A failed transfer does not alter balances or leave journal/outbox records. Idempotency records are permanent for as long as the transaction journal is retained.

## Outbox and Kafka delivery

`OutboxDispatcher` claims batches of unpublished records using short-lived SQL leases, publishes with Kafka acknowledgements and producer idempotence enabled, then marks each record published. If the process crashes after Kafka accepts an event but before SQL marks it published, the lease expires and the event may be sent again. This is expected **at-least-once delivery**.

The worker commits a Kafka offset only after applying the event to SQL. It writes the two account projection deltas and the unique processed-event ID in one SQL transaction. If a database write or offset commit fails, it retries that same record; replay after a crash is harmless.

## Consistency and failure behavior

| Failure | Result |
|---|---|
| SQL is unavailable | The transfer is not acknowledged; no in-memory fallback is used. |
| Kafka is unavailable | Transfers still commit with a durable outbox record; the relay retries. |
| Engine stops after SQL commit | The committed transfer and event intent survive restart. |
| Worker stops after projection write | Kafka replay hits the processed-event key and does not apply the balance twice. |
| Same request is retried | The original transaction is returned; a changed payload with the same ID conflicts. |
| Malformed Kafka payload | The worker logs and commits past the bad record to avoid blocking its partition. In production, route it to a monitored dead-letter topic instead. |

The authoritative account balances are strongly consistent with committed transactions. The worker's separate balance projection is eventually consistent; the dashboard shows its lag. Kafka/SQL consumer processing is not a distributed exactly-once transaction.

## Local topology and scaling

Compose runs one Kafka KRaft broker and one SQL Server Developer container. No ZooKeeper or Redis is needed. This is a local demonstration topology, not a high-availability deployment.

For production, provision the database schema with a migration/deployment identity, run SQL and Kafka with replicated storage and backups, use Kafka replication and carefully sized partitions, secure broker/database/API traffic, protect credentials, add authentication and authorization, and monitor relay retries, outbox age, consumer lag, SQL lock waits, and failed transactions. Benchmark on representative hardware before making throughput or latency claims.
