-- Create Database
IF NOT EXISTS (SELECT * FROM sys.databases WHERE name = 'LedgerDb')
BEGIN
    CREATE DATABASE LedgerDb;
END
GO

USE LedgerDb;
GO

-- Create Ledger Table
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Ledger]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[Ledger] (
        [Id] BIGINT IDENTITY(1,1) PRIMARY KEY,
        [TransactionId] NVARCHAR(255) NOT NULL UNIQUE,
        [FromAccount] NVARCHAR(100) NOT NULL,
        [ToAccount] NVARCHAR(100) NOT NULL,
        [Amount] DECIMAL(18,2) NOT NULL,
        [Date] DATETIME2 NOT NULL,
        [CreatedAt] DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        INDEX IX_Ledger_TransactionId ([TransactionId]),
        INDEX IX_Ledger_FromAccount ([FromAccount]),
        INDEX IX_Ledger_ToAccount ([ToAccount]),
        INDEX IX_Ledger_Date ([Date])
    );
END
GO

-- Create Accounts Table for Reporting
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Accounts]') AND type in (N'U'))
BEGIN
    CREATE TABLE [dbo].[Accounts] (
        [AccountId] NVARCHAR(100) PRIMARY KEY,
        [Balance] DECIMAL(18,2) NOT NULL DEFAULT 0,
        [LastUpdated] DATETIME2 NOT NULL DEFAULT GETUTCDATE()
    );
END
GO

PRINT 'Database initialization completed successfully.';
GO

