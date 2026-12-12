SET NOCOUNT ON;

IF OBJECT_ID(N'dbo.Accounts', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Accounts
    (
        AccountId NVARCHAR(100) NOT NULL CONSTRAINT PK_Accounts PRIMARY KEY,
        Balance DECIMAL(19, 2) NOT NULL CONSTRAINT DF_Accounts_Balance DEFAULT (0),
        CreatedAtUtc DATETIME2(3) NOT NULL CONSTRAINT DF_Accounts_CreatedAtUtc DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT CK_Accounts_Balance_Valid CHECK
            (AccountId = N'system:opening-equity' OR Balance >= 0)
    );
END;

IF COL_LENGTH(N'dbo.Accounts', N'CreatedAtUtc') IS NULL
BEGIN
    ALTER TABLE dbo.Accounts
    ADD CreatedAtUtc DATETIME2(3) NOT NULL
        CONSTRAINT DF_Accounts_CreatedAtUtc DEFAULT (SYSUTCDATETIME());
END;

IF EXISTS
(
    SELECT 1
    FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.Accounts')
      AND name = N'Balance'
      AND (precision < 19 OR scale <> 2)
)
BEGIN
    ALTER TABLE dbo.Accounts ALTER COLUMN Balance DECIMAL(19, 2) NOT NULL;
END;

IF EXISTS
(
    SELECT 1 FROM sys.check_constraints
    WHERE parent_object_id = OBJECT_ID(N'dbo.Accounts')
      AND name = N'CK_Accounts_Balance_NonNegative'
)
BEGIN
    ALTER TABLE dbo.Accounts DROP CONSTRAINT CK_Accounts_Balance_NonNegative;
END;

IF NOT EXISTS
(
    SELECT 1 FROM sys.check_constraints
    WHERE parent_object_id = OBJECT_ID(N'dbo.Accounts')
      AND name = N'CK_Accounts_Balance_Valid'
)
BEGIN
    ALTER TABLE dbo.Accounts WITH CHECK
    ADD CONSTRAINT CK_Accounts_Balance_Valid CHECK
        (AccountId = N'system:opening-equity' OR Balance >= 0);
END;

IF OBJECT_ID(N'dbo.Transactions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Transactions
    (
        TransactionId NVARCHAR(120) NOT NULL CONSTRAINT PK_Transactions PRIMARY KEY,
        TransactionType NVARCHAR(20) NOT NULL CONSTRAINT DF_Transactions_TransactionType DEFAULT (N'transfer'),
        FromAccount NVARCHAR(100) NOT NULL,
        ToAccount NVARCHAR(100) NOT NULL,
        Amount DECIMAL(19, 2) NOT NULL,
        CreatedAtUtc DATETIME2(3) NOT NULL,
        CONSTRAINT CK_Transactions_Amount_Positive CHECK (Amount > 0),
        CONSTRAINT FK_Transactions_FromAccount FOREIGN KEY (FromAccount) REFERENCES dbo.Accounts(AccountId),
        CONSTRAINT FK_Transactions_ToAccount FOREIGN KEY (ToAccount) REFERENCES dbo.Accounts(AccountId)
    );
    CREATE INDEX IX_Transactions_CreatedAtUtc ON dbo.Transactions(CreatedAtUtc DESC);
    CREATE INDEX IX_Transactions_FromAccount ON dbo.Transactions(FromAccount, CreatedAtUtc DESC);
    CREATE INDEX IX_Transactions_ToAccount ON dbo.Transactions(ToAccount, CreatedAtUtc DESC);
END;

IF COL_LENGTH(N'dbo.Transactions', N'TransactionType') IS NULL
BEGIN
    ALTER TABLE dbo.Transactions
    ADD TransactionType NVARCHAR(20) NOT NULL
        CONSTRAINT DF_Transactions_TransactionType DEFAULT (N'transfer');
END;

IF OBJECT_ID(N'dbo.LedgerEntries', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LedgerEntries
    (
        EntryId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_LedgerEntries PRIMARY KEY,
        TransactionId NVARCHAR(120) NOT NULL,
        AccountId NVARCHAR(100) NOT NULL,
        Direction CHAR(1) NOT NULL,
        Amount DECIMAL(19, 2) NOT NULL,
        CreatedAtUtc DATETIME2(3) NOT NULL,
        CONSTRAINT FK_LedgerEntries_Transaction FOREIGN KEY (TransactionId) REFERENCES dbo.Transactions(TransactionId),
        CONSTRAINT FK_LedgerEntries_Account FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(AccountId),
        CONSTRAINT CK_LedgerEntries_Direction CHECK (Direction IN ('D', 'C')),
        CONSTRAINT CK_LedgerEntries_Amount_Positive CHECK (Amount > 0)
    );
    CREATE INDEX IX_LedgerEntries_AccountId ON dbo.LedgerEntries(AccountId, CreatedAtUtc DESC);
END;

IF OBJECT_ID(N'dbo.OutboxMessages', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OutboxMessages
    (
        EventId NVARCHAR(120) NOT NULL CONSTRAINT PK_OutboxMessages PRIMARY KEY,
        Payload NVARCHAR(MAX) NOT NULL,
        OccurredAtUtc DATETIME2(3) NOT NULL,
        PublishedAtUtc DATETIME2(3) NULL,
        ClaimedUntilUtc DATETIME2(3) NULL,
        Attempts INT NOT NULL CONSTRAINT DF_OutboxMessages_Attempts DEFAULT (0),
        LastError NVARCHAR(1000) NULL
    );
    CREATE INDEX IX_OutboxMessages_Pending ON dbo.OutboxMessages(PublishedAtUtc, ClaimedUntilUtc, OccurredAtUtc);
END;

IF OBJECT_ID(N'dbo.ProcessedEvents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ProcessedEvents
    (
        EventId NVARCHAR(120) NOT NULL CONSTRAINT PK_ProcessedEvents PRIMARY KEY,
        ProcessedAtUtc DATETIME2(3) NOT NULL CONSTRAINT DF_ProcessedEvents_ProcessedAtUtc DEFAULT (SYSUTCDATETIME())
    );
END;

IF OBJECT_ID(N'dbo.AccountBalanceProjections', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccountBalanceProjections
    (
        AccountId NVARCHAR(100) NOT NULL CONSTRAINT PK_AccountBalanceProjections PRIMARY KEY,
        Balance DECIMAL(38, 2) NOT NULL CONSTRAINT DF_AccountBalanceProjections_Balance DEFAULT (0),
        UpdatedAtUtc DATETIME2(3) NOT NULL CONSTRAINT DF_AccountBalanceProjections_UpdatedAtUtc DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_AccountBalanceProjections_Account FOREIGN KEY (AccountId) REFERENCES dbo.Accounts(AccountId)
    );
END;

BEGIN TRANSACTION;

IF NOT EXISTS (SELECT 1 FROM dbo.Accounts WHERE AccountId = N'system:opening-equity')
    INSERT dbo.Accounts (AccountId, Balance) VALUES (N'system:opening-equity', 0);

IF NOT EXISTS (SELECT 1 FROM dbo.Accounts WHERE AccountId = N'alice')
    INSERT dbo.Accounts (AccountId, Balance) VALUES (N'alice', 10000.00);
IF NOT EXISTS (SELECT 1 FROM dbo.Accounts WHERE AccountId = N'bob')
    INSERT dbo.Accounts (AccountId, Balance) VALUES (N'bob', 5000.00);
IF NOT EXISTS (SELECT 1 FROM dbo.Accounts WHERE AccountId = N'charlie')
    INSERT dbo.Accounts (AccountId, Balance) VALUES (N'charlie', 2500.00);

DECLARE @OpeningEntries TABLE
(
    TransactionId NVARCHAR(120) NOT NULL,
    AccountId NVARCHAR(100) NOT NULL,
    Amount DECIMAL(19, 2) NOT NULL
);

INSERT @OpeningEntries (TransactionId, AccountId, Amount)
SELECT N'opening:' + AccountId, AccountId, Balance
FROM dbo.Accounts
WHERE AccountId IN (N'alice', N'bob', N'charlie')
  AND Balance > 0
  AND NOT EXISTS
  (
      SELECT 1 FROM dbo.Transactions AS t
      WHERE t.TransactionId = N'opening:' + dbo.Accounts.AccountId
  );

IF EXISTS (SELECT 1 FROM @OpeningEntries)
BEGIN
    UPDATE dbo.Accounts
    SET Balance = Balance - (SELECT SUM(Amount) FROM @OpeningEntries)
    WHERE AccountId = N'system:opening-equity';

    INSERT dbo.Transactions
        (TransactionId, TransactionType, FromAccount, ToAccount, Amount, CreatedAtUtc)
    SELECT TransactionId, N'opening', N'system:opening-equity', AccountId, Amount, SYSUTCDATETIME()
    FROM @OpeningEntries;

    INSERT dbo.LedgerEntries (TransactionId, AccountId, Direction, Amount, CreatedAtUtc)
    SELECT TransactionId, N'system:opening-equity', 'D', Amount, SYSUTCDATETIME()
    FROM @OpeningEntries
    UNION ALL
    SELECT TransactionId, AccountId, 'C', Amount, SYSUTCDATETIME()
    FROM @OpeningEntries;
END;

UPDATE dbo.Accounts
SET Balance = COALESCE
(
    (
        SELECT SUM(CASE Direction WHEN 'C' THEN Amount ELSE -Amount END)
        FROM dbo.LedgerEntries
        WHERE AccountId = N'system:opening-equity'
    ),
    0
)
WHERE AccountId = N'system:opening-equity';

INSERT dbo.AccountBalanceProjections (AccountId, Balance)
SELECT a.AccountId, a.Balance
FROM dbo.Accounts AS a
WHERE NOT EXISTS
(
    SELECT 1 FROM dbo.AccountBalanceProjections AS p WHERE p.AccountId = a.AccountId
);

UPDATE p
SET Balance = a.Balance, UpdatedAtUtc = SYSUTCDATETIME()
FROM dbo.AccountBalanceProjections AS p
JOIN dbo.Accounts AS a ON a.AccountId = p.AccountId
WHERE a.AccountId = N'system:opening-equity';

COMMIT TRANSACTION;
