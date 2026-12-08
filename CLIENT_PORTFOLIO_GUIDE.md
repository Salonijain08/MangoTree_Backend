# Client-wise Stock Portfolio Backend (new additive API)

This addition preserves all original `/api/holdings`, `/api/holdings/{id}/sales`, `/api/dashboard`, authentication and other endpoints. **Existing user-level holdings are NOT automatically assigned to clients.** Use new endpoints with the frontend, and plan a separately approved migration for old records if needed.

## Files changed/added

- `Models/ClientPortfolioModels.cs` (new): Client code/name, client purchases, sales and FIFO allocations
- `Controllers/ClientsController.cs` (new): client directory, import, trades, portfolio and overview
- `Data/AppDbContext.cs` (edited): new DbSets and EF Core indexes/relations

## Apply database schema BEFORE using the new endpoints

1. Back up the development/production database.
2. From your VS 2022 project directory with SDK 8 and `dotnet-ef` installed, generate the EF migration *against the intended provider*:

   ```powershell
   dotnet ef migrations add AddClientPortfolio --context AppDbContext
   ```

3. **Review the generated migration carefully**. The original app uses SQL Server in `Development` and PostgreSQL in `Production`. A migration scaffolded with SQL Server column types can be incompatible with PostgreSQL, and vice versa. Keep provider-specific migration chains (or generate separate provider-specific SQL scripts) before applying it to each database. DO NOT apply the generated migration blindly to Supabase.
4. Apply a reviewed provider-correct migration to your local DB first, then production only after testing and backup:

   ```powershell
   dotnet ef database update
   ```

5. Do not call `EnsureCreated()` on an existing database. It does not replace migrations.

**This package contains source changes only, not a generated or applied migration.** The container used to prepare this project lacks the .NET SDK, so compilation and migration generation could not be run here. Please build and test locally before deployment.

## Authentication

All `/api/clients` routes require the same Bearer JWT as the old API. All client codes are scoped to the authenticated user. Other users cannot read or trade another user's clients.

## Endpoints

| Method | Path | Action |
|---|---|---|
| POST | `/api/clients` | Register `{ "clientCode": "CL001", "name": "Client One" }` |
| GET | `/api/clients` | Client directory: code -> name |
| PUT | `/api/clients/CL001` | Change name, code immutable; body includes original code |
| POST | `/api/clients/CL001/purchases` | Manual purchase |
| GET | `/api/clients/CL001/purchases` | Purchase lots, remaining quantity |
| POST | `/api/clients/CL001/sales` | Sell stock via FIFO, with detailed lot allocations |
| GET | `/api/clients/CL001/sales` | Sales plus realized P/L and allocation history |
| GET | `/api/clients/CL001/portfolio` | Per-stock/client holdings, remaining cost, realized/unrealized P/L |
| GET | `/api/clients/overview` | Aggregated summary across clients |
| POST | `/api/clients/import-excel` | Multipart field `file`; client-wise Excel purchase import |

### Manual purchase JSON

```json
{
  "symbol": "NAVINFLUOR", "buyingDate": "2026-07-20", "quantity": 20,
  "buyPrice": 7900, "serialNo": 12
}
```

`serialNo` is optional for manual trades, but must be unique across a user's purchases. Old and new ledgers use separate serial namespaces.

### Sell JSON

```json
{ "symbol": "NAVINFLUOR", "sellingDate": "2026-11-30", "quantity": 30, "salePrice": 8100 }
```

The request does not need or use `exchange`. FIFO is **client + symbol**, sorted by **BuyingDate ASC, SerialNo ASC, Id ASC**. Never sells shares owned by another client. Stored allocations provide auditable realized P/L.

A sale cannot be entered earlier than an existing later sale for that client/symbol; such a backdated entry would require recalculating past FIFO. Purchases with buying dates on/before the latest sale date are similarly rejected; later purchases are allowed. Sale edits/deletions are deliberately not implemented since they need audited FIFO replay/reversal logic.

### Excel format

Add `CLIENT CODE` as a column. The import expects columns (order independent):

`SERIAL NO | CLIENT CODE | SYMBOL | EXCHANGE (optional, ignored) | BUYING DATE | QUANTITY | BUY PRICE`

Sample row: `1 | CL001 | NAVINFLUOR | NSE | 20/07/2026 | 20 | 7900`

Create clients before importing; unregistered codes fail the **entire** import. Serial numbers must be unique within the spreadsheet and against already stored purchases for that login user. Identical existing imported rows are skipped; changed rows fail the import rather than silently rewriting past transactions. Uploading new lots that predate an already recorded sale is rejected. This is a non-destructive append/idempotent import, **not** a delete/sync replacement of the existing account.

### Example FIFO

Client `CL001`, `NAVINFLUOR`:

- Serial 4, 20 July 2026: 20 shares @ 7,800
- Serial 9, 22 October 2026: 20 shares @ 7,950
- Sell 30 on 30 November 2026 @ 8,100

Allocation: 20 from July lot and 10 from October lot. Cost = 20*7800 + 10*7950 = 235,500; proceeds = 243,000; realized P/L = 7,500. 10 October shares remain.

### Valuation warning

Valuation uses the latest existing `StockClosingPrices` cache for the symbol. The old price cache stores exchange-specific observations; when multiple exchanges are present it currently chooses the newest date and a deterministic exchange ordering. **This is not guaranteed to be the correct instrument/series price**. Ownership and FIFO are exchange-independent, but price sourcing should be standardized by a canonical instrument identifier later. Missing closing prices cause `currentValue` and `unrealizedProfitLoss` to be null and `valuationComplete` false, not invented zero profit.

### Safety/operations

- Only source files and a guide are in this ZIP: the original `appsettings*.json`, `.git`, `.vs`, `bin` and `obj` are intentionally excluded to avoid sharing secrets and bulky build artifacts. Keep your own existing local configuration.
- Before replacing files, copy your working project to a backup branch/folder.
- Do not deploy until EF migration is applied and all endpoints are tested.
- Add tests for simultaneous sales, duplicate serials, numeric precision, and new purchases after sale.

## Optional manual SQL schema scripts

`DatabaseScripts/ClientPortfolio.SqlServer.sql` and `DatabaseScripts/ClientPortfolio.PostgreSQL.sql` implement the new tables for the respective databases. They are an **alternative to generating/applying a matching EF migration, not an additional step**. Do NOT apply both an EF migration and these scripts to the same database: EF's migration history would otherwise be inconsistent. If you choose SQL scripts, reconcile a future EF migration/snapshot baseline so EF doesn't attempt to create the same tables later. Always review and back up first; neither script was executed here.
