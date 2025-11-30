# Architecture Deep Dive

## System Overview

This ledger system implements a **CQRS (Command Query Responsibility Segregation)** pattern with a clear separation between the **write path** (hot path) and **read path** (cold path).

## Architecture Diagram

```
┌─────────────┐
│   Client    │
│  (gRPC)     │
└──────┬──────┘
       │
       ▼
┌─────────────────────────────────────┐
│      Ledger.Engine (Hot Path)      │
│  ┌───────────────────────────────┐  │
│  │  1. Receive Transaction       │  │
│  │  2. Execute Redis Lua Script  │  │
│  │     - Check Idempotency      │  │
│  │     - Check Balance          │  │
│  │     - Atomic Transfer        │  │
│  │  3. Publish to Kafka          │  │
│  │  4. Return Success (~5-10ms) │  │
│  └───────────────────────────────┘  │
└──────┬──────────────────┬────────────┘
       │                  │
       ▼                  ▼
   ┌───────┐        ┌──────────┐
   │ Redis │        │  Kafka   │
   │(State)│        │  (WAL)   │
   └───────┘        └────┬─────┘
                          │
                          ▼
              ┌───────────────────────┐
              │ Ledger.Worker         │
              │ (Cold Path)           │
              │ ┌───────────────────┐ │
              │ │ 1. Consume Kafka  │ │
              │ │ 2. Save to SQL    │ │
              │ │ 3. Commit Offset  │ │
              │ └───────────────────┘ │
              └───────────┬───────────┘
                          │
                          ▼
                    ┌──────────┐
                    │SQL Server│
                    │(Audit)   │
                    └──────────┘
```

## Component Details

### 1. Ledger.Engine (Hot Path)

**Purpose**: Handle transaction requests with minimal latency.

**Technology Stack**:
- **gRPC**: Binary protocol for low-latency communication
- **Redis**: In-memory data store for account balances
- **Kafka**: Event streaming for write-ahead logging

**Flow**:
1. Client sends `TransactionRequest` via gRPC
2. Service validates request (amount > 0, accounts differ, etc.)
3. **Redis Lua Script** executes atomically:
   - Checks idempotency key (prevents duplicates)
   - Checks source account balance
   - Deducts from source (in cents)
   - Adds to destination (in cents)
   - Sets idempotency key with expiry
4. If successful, publish event to Kafka
5. Return success response to client

**Performance Characteristics**:
- Redis operations: <1ms
- Kafka publish: ~2-3ms
- Total latency: ~5-10ms (P50)

### 2. Redis Lua Script (Atomic Transfer)

**File**: `src/Ledger.Engine/Scripts/atomic_transfer.lua`

**Why Lua?**
- Redis executes Lua scripts **atomically**
- No other Redis command can run while script executes
- Eliminates race conditions completely

**Script Logic**:
```lua
1. Validate amount > 0
2. Check if transaction ID exists (idempotency)
3. Get source account balance (stored as cents)
4. Compare: currentBalanceCents >= amountCents
5. If sufficient:
   - DECRBY source account
   - INCRBY destination account
   - SET idempotency key with expiry
6. Return result code (0 = success, -1 = duplicate, -2 = insufficient funds)
```

**Key Design Decisions**:
- Balances stored as **integers (cents)** to avoid floating-point precision issues
- Idempotency keys expire after 24 hours (configurable)
- All operations happen in a single atomic script

### 3. Kafka (Write-Ahead Log)

**Purpose**: Ensure zero data loss and enable event sourcing.

**Topic**: `transactions-topic`

**Event Schema**:
```json
{
  "id": "transaction-uuid",
  "fromAccount": "alice",
  "toAccount": "bob",
  "amount": 100.50,
  "timestamp": "2024-01-15T10:30:00Z"
}
```

**Why Kafka?**
- **Append-only log**: Perfect for audit trail
- **Durability**: Messages are persisted to disk
- **Replay capability**: Can reprocess events if needed
- **Decoupling**: Hot path doesn't wait for SQL Server

### 4. Ledger.Worker (Cold Path)

**Purpose**: Reconcile Kafka events to SQL Server for reporting and audit.

**Technology Stack**:
- **Kafka Consumer**: Reads from `transactions-topic`
- **SQL Server**: Persistent storage with ACID guarantees
- **Background Service**: Runs continuously

**Flow**:
1. Subscribe to Kafka topic
2. Consume messages one at a time
3. Deserialize `TransactionCreatedEvent`
4. **Idempotent insert** to SQL Server:
   ```sql
   IF NOT EXISTS (SELECT 1 FROM Ledger WHERE TransactionId = @Id)
   BEGIN
       INSERT INTO Ledger ...
   END
   ```
5. **Only commit Kafka offset after SQL success**
   - If SQL fails, Kafka retries the message
   - Ensures zero data loss

**Performance Characteristics**:
- SQL insert: ~10-50ms
- Typical lag: ~100-500ms behind hot path
- Throughput: Can process 1000+ events/second

### 5. SQL Server (Audit & Reporting)

**Purpose**: Persistent storage for compliance, reporting, and analytics.

**Schema**:
```sql
CREATE TABLE Ledger (
    Id BIGINT IDENTITY(1,1) PRIMARY KEY,
    TransactionId NVARCHAR(255) UNIQUE,
    FromAccount NVARCHAR(100),
    ToAccount NVARCHAR(100),
    Amount DECIMAL(18,2),
    Date DATETIME2,
    CreatedAt DATETIME2 DEFAULT GETUTCDATE()
)
```

**Indexes**:
- `IX_Ledger_TransactionId`: Fast idempotency checks
- `IX_Ledger_FromAccount`: Fast account queries
- `IX_Ledger_ToAccount`: Fast account queries
- `IX_Ledger_Date`: Time-based queries

## Data Flow Example

### Scenario: Alice transfers $100 to Bob

1. **Client Request** (t=0ms):
   ```
   TransactionRequest {
     transaction_id: "tx-12345"
     from_account: "alice"
     to_account: "bob"
     amount: 100.00
   }
   ```

2. **Redis Lua Script** (t=1ms):
   - Check: `EXISTS tx:tx-12345` → false
   - Check: `GET account:alice` → 1000000 (cents = $10,000)
   - Execute: `DECRBY account:alice 10000` → 990000
   - Execute: `INCRBY account:bob 10000` → 10000
   - Execute: `SET tx:tx-12345 "PROCESSED" EX 86400`

3. **Kafka Publish** (t=3ms):
   ```json
   {
     "id": "tx-12345",
     "fromAccount": "alice",
     "toAccount": "bob",
     "amount": 100.00,
     "timestamp": "2024-01-15T10:30:00Z"
   }
   ```

4. **Client Response** (t=5ms):
   ```
   TransactionResponse {
     success: true
     message: "Transaction accepted"
   }
   ```

5. **Worker Processing** (t=100ms):
   - Consume from Kafka
   - Insert into SQL Server
   - Commit Kafka offset

## Consistency Model

### Immediate Consistency (Hot Path)
- Redis balances are **immediately consistent**
- All reads after a successful write see the updated balance
- No replication lag (single Redis instance)

### Eventual Consistency (Cold Path)
- SQL Server is **eventually consistent**
- Typical lag: 100-500ms
- Acceptable for audit/reporting use cases

### Idempotency Guarantees
- **Redis**: Transaction ID checked before processing
- **SQL**: `IF NOT EXISTS` prevents duplicate inserts
- **Result**: Safe to retry failed requests

## Failure Scenarios

### 1. Redis Failure
- **Impact**: Hot path unavailable
- **Mitigation**: Redis replication, failover to standby
- **Data Loss**: None (Kafka has all events)

### 2. Kafka Failure
- **Impact**: Events not published (but Redis transaction succeeds)
- **Mitigation**: Retry logic, Kafka replication
- **Data Loss**: Potential (if Redis crashes before Kafka recovers)

### 3. SQL Server Failure
- **Impact**: Reconciliation stops, but hot path continues
- **Mitigation**: Kafka retains messages, worker retries on recovery
- **Data Loss**: None (Kafka is source of truth)

### 4. Network Partition
- **Hot Path ↔ Redis**: Transaction fails (safe)
- **Hot Path ↔ Kafka**: Transaction succeeds in Redis, but event may be lost
- **Worker ↔ SQL**: Worker retries when connection restored

## Scaling Strategies

### Horizontal Scaling

1. **Ledger.Engine**:
   - Run multiple instances
   - Load balance gRPC requests
   - Each instance connects to same Redis/Kafka

2. **Ledger.Worker**:
   - Run multiple instances in same consumer group
   - Kafka automatically distributes partitions
   - Each worker processes different partitions

3. **Redis**:
   - Use Redis Cluster for sharding
   - Or Redis Sentinel for high availability

4. **Kafka**:
   - Add more partitions to increase parallelism
   - Replicate topics for durability

### Vertical Scaling

- Increase Redis memory
- Increase Kafka broker resources
- Optimize SQL Server indexes

## Performance Optimization

### Redis
- Use connection pooling
- Pipeline commands when possible
- Monitor memory usage

### Kafka
- Tune producer batch size
- Adjust consumer fetch size
- Monitor lag

### SQL Server
- Use bulk inserts for high-volume reconciliation
- Optimize indexes
- Consider partitioning by date

## Monitoring & Observability

### Key Metrics

1. **Hot Path**:
   - Request latency (P50, P95, P99)
   - Throughput (TPS)
   - Error rate
   - Redis operation latency

2. **Cold Path**:
   - Kafka consumer lag
   - SQL insert latency
   - Reconciliation rate

3. **Infrastructure**:
   - Redis memory usage
   - Kafka topic size
   - SQL Server connection pool

### Recommended Tools

- **APM**: Application Performance Monitoring (e.g., Datadog, New Relic)
- **Distributed Tracing**: OpenTelemetry
- **Metrics**: Prometheus + Grafana
- **Logging**: Structured logging (Serilog, NLog)

## Security Considerations

1. **Authentication**: Add gRPC authentication (mTLS, JWT)
2. **Authorization**: Implement role-based access control
3. **Encryption**: Encrypt data in transit (TLS) and at rest
4. **Audit**: SQL Server provides complete audit trail
5. **Secrets**: Use secret management (Azure Key Vault, AWS Secrets Manager)

## Future Enhancements

1. **Event Sourcing**: Rebuild state from Kafka events
2. **CQRS Read Models**: Optimized views for common queries
3. **Saga Pattern**: Multi-step transactions
4. **Circuit Breakers**: Resilience patterns
5. **Rate Limiting**: Prevent abuse
6. **Multi-Currency**: Support different currencies
7. **Real-time Analytics**: Stream processing with Kafka Streams

