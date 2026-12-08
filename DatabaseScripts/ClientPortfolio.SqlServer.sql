-- SQL Server development database migration, assumes dbo.Users(Id) already exists.
-- BACK UP THE DATABASE BEFORE APPLYING. Execute only once, after review.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.PortfolioClients', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PortfolioClients (
        Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
        UserId int NOT NULL,
        ClientCode nvarchar(40) NOT NULL,
        Name nvarchar(150) NOT NULL,
        CreatedAtUtc datetime2 NOT NULL,
        CONSTRAINT FK_PortfolioClients_Users_UserId FOREIGN KEY (UserId) REFERENCES dbo.Users(Id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PortfolioClients_UserId_ClientCode' AND object_id = OBJECT_ID('dbo.PortfolioClients'))
    CREATE UNIQUE INDEX IX_PortfolioClients_UserId_ClientCode ON dbo.PortfolioClients(UserId, ClientCode);

IF OBJECT_ID(N'dbo.ClientStockPurchases', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClientStockPurchases (
        Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
        UserId int NOT NULL,
        PortfolioClientId int NOT NULL,
        Symbol nvarchar(30) NOT NULL,
        SerialNo int NOT NULL,
        ImportedFromExcel bit NOT NULL,
        BuyingDate date NOT NULL,
        Quantity decimal(18,4) NOT NULL,
        BuyPrice decimal(18,4) NOT NULL,
        CreatedAtUtc datetime2 NOT NULL,
        CONSTRAINT FK_ClientStockPurchases_PortfolioClients_PortfolioClientId FOREIGN KEY (PortfolioClientId) REFERENCES dbo.PortfolioClients(Id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClientStockPurchases_UserId_SerialNo' AND object_id = OBJECT_ID('dbo.ClientStockPurchases'))
    CREATE UNIQUE INDEX IX_ClientStockPurchases_UserId_SerialNo ON dbo.ClientStockPurchases(UserId, SerialNo);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClientStockPurchases_PortfolioClientId_Symbol_BuyingDate_SerialNo' AND object_id = OBJECT_ID('dbo.ClientStockPurchases'))
    CREATE INDEX IX_ClientStockPurchases_PortfolioClientId_Symbol_BuyingDate_SerialNo ON dbo.ClientStockPurchases(PortfolioClientId, Symbol, BuyingDate, SerialNo);

IF OBJECT_ID(N'dbo.ClientStockSales', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClientStockSales (
        Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
        UserId int NOT NULL,
        PortfolioClientId int NOT NULL,
        Symbol nvarchar(30) NOT NULL,
        SellingDate date NOT NULL,
        Quantity decimal(18,4) NOT NULL,
        SalePrice decimal(18,4) NOT NULL,
        CreatedAtUtc datetime2 NOT NULL,
        CONSTRAINT FK_ClientStockSales_PortfolioClients_PortfolioClientId FOREIGN KEY (PortfolioClientId) REFERENCES dbo.PortfolioClients(Id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClientStockSales_PortfolioClientId_Symbol_SellingDate' AND object_id = OBJECT_ID('dbo.ClientStockSales'))
    CREATE INDEX IX_ClientStockSales_PortfolioClientId_Symbol_SellingDate ON dbo.ClientStockSales(PortfolioClientId, Symbol, SellingDate);

IF OBJECT_ID(N'dbo.ClientStockSaleAllocations', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClientStockSaleAllocations (
        Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
        ClientStockSaleId int NOT NULL,
        ClientStockPurchaseId int NOT NULL,
        Quantity decimal(18,4) NOT NULL,
        BuyPrice decimal(18,4) NOT NULL,
        BuyingDate date NOT NULL,
        CONSTRAINT FK_ClientStockSaleAllocations_ClientStockSales_ClientStockSaleId FOREIGN KEY (ClientStockSaleId) REFERENCES dbo.ClientStockSales(Id) ON DELETE CASCADE,
        CONSTRAINT FK_ClientStockSaleAllocations_ClientStockPurchases_ClientStockPurchaseId FOREIGN KEY (ClientStockPurchaseId) REFERENCES dbo.ClientStockPurchases(Id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClientStockSaleAllocations_ClientStockSaleId_ClientStockPurchaseId' AND object_id = OBJECT_ID('dbo.ClientStockSaleAllocations'))
    CREATE UNIQUE INDEX IX_ClientStockSaleAllocations_ClientStockSaleId_ClientStockPurchaseId ON dbo.ClientStockSaleAllocations(ClientStockSaleId, ClientStockPurchaseId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ClientStockSaleAllocations_ClientStockPurchaseId' AND object_id = OBJECT_ID('dbo.ClientStockSaleAllocations'))
    CREATE INDEX IX_ClientStockSaleAllocations_ClientStockPurchaseId ON dbo.ClientStockSaleAllocations(ClientStockPurchaseId);
COMMIT TRANSACTION;
