using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StockPortfolio.Api.Data;
using StockPortfolio.Api.DTOs;
using StockPortfolio.Api.Helpers;
using StockPortfolio.Api.Models;
using StockPortfolio.Api.Services;

namespace StockPortfolio.Api.Controllers;

[ApiController, Route("api/holdings"), Authorize]
public sealed class HoldingsController(
    AppDbContext db,
    IExcelImportService excel,
    IOneDriveExcelService oneDriveExcel,
    HoldingsPriceService prices,
    ILogger<HoldingsController> logger) : ControllerBase
{
    // =========================================================
    // GET ALL HOLDINGS
    // =========================================================

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] DateOnly? date,
        CancellationToken ct)
    {
        try
        {
            return Ok(
                (await prices.GetAsync(
                    User.GetUserId(),
                    date,
                    false,
                    null,
                    ct)).Items);
        }
        catch (MarketDataException ex)
        {
            return PriceError(ex);
        }
    }


    // =========================================================
    // GET PRICES
    // =========================================================

    [HttpGet("prices")]
    public async Task<IActionResult> GetPrices(
        [FromQuery] DateOnly? date,
        CancellationToken ct)
    {
        try
        {
            return Ok(
                await prices.GetAsync(
                    User.GetUserId(),
                    date,
                    false,
                    null,
                    ct));
        }
        catch (MarketDataException ex)
        {
            return PriceError(ex);
        }
    }


    // =========================================================
    // GET HOLDING BY ID
    // =========================================================

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var item = await Owned()
            .SingleOrDefaultAsync(
                x => x.Id == id);

        return item is null
            ? NotFound()
            : Ok(item.ToResponse() with { PortfolioClientId = item.PortfolioClientId });
    }


    // =========================================================
    // CREATE HOLDING / PURCHASE
    // =========================================================

    [HttpPost]
    public async Task<IActionResult> Create(
        CreateHoldingRequest request)
    {
        var error = ValidateHolding(
            request.BuyingQuantity,
            request.BuyingPrice);

        if (error is not null)
        {
            return BadRequest(
                new
                {
                    message = error
                });
        }


        string symbol;

        try
        {
            symbol = TradingSymbols.Normalize(
                request.Symbol,
                request.Exchange).Trim().ToUpperInvariant();
        }
        catch (MarketDataException ex)
        {
            return PriceError(ex);
        }


        var userId = User.GetUserId();
        var clientCode = (request.ClientCode ?? "").Trim().ToUpperInvariant();
        if (clientCode.Length is < 1 or > 40)
            return BadRequest(new { message = "Client Code is required (1-40 characters)." });

        var client = await db.PortfolioClients.SingleOrDefaultAsync(x =>
            x.UserId == userId && x.ClientCode == clientCode);
        if (client is null)
            return BadRequest(new { message = $"Client Code '{clientCode}' is not registered." });

        var exchange = request.Exchange
            .Trim()
            .ToUpperInvariant();


        // =====================================================
        // CHECK WHETHER SAME STOCK ALREADY EXISTS
        // =====================================================

        var existing = await Owned()
            .SingleOrDefaultAsync(
                x =>
                    x.Symbol.Trim().ToUpper() == symbol &&
                    x.PortfolioClientId == client.Id);


        // =====================================================
        // EXISTING HOLDING
        // =====================================================

        if (existing is not null)
        {
            var serial =
                await GetNextSerialNo(userId);


            var purchase = new StockPurchase
            {
                UserId = userId,

                StockHoldingId = existing.Id,

                // Normal display/internal serial
                SerialNo = serial,

                // Manual POST purchase
                ExcelSerialNo = null,

                // Purchase source
                ImportSource = "MANUAL",

                BuyingDate =
                    request.BuyingDate,

                BuyingQuantity =
                    request.BuyingQuantity,

                BuyingPrice =
                    request.BuyingPrice,

                CreatedAtUtc =
                    DateTime.UtcNow
            };


            db.StockPurchases.Add(
                purchase);

            existing.Purchases.Add(
                purchase);


            // -------------------------------------------------
            // Update company name if provided
            // -------------------------------------------------

            if (!string.IsNullOrWhiteSpace(
                    request.CompanyName))
            {
                existing.CompanyName =
                    request.CompanyName.Trim();
            }


            // -------------------------------------------------
            // Update instrument key if provided
            // -------------------------------------------------

            if (string.Equals(existing.Exchange, exchange, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(request.InstrumentKey))
            {
                existing.InstrumentKey =
                    request.InstrumentKey.Trim();
            }


            // -------------------------------------------------
            // Recalculate weighted average
            // -------------------------------------------------

            HoldingAggregationService.Recalculate(
                existing);


            await db.SaveChangesAsync();


            // -------------------------------------------------
            // Load sales before response
            // -------------------------------------------------

            await db.Entry(existing)
                .Collection(x => x.Sales)
                .LoadAsync();


            return Ok(
                existing.ToResponse() with { PortfolioClientId = existing.PortfolioClientId });
        }


        // =====================================================
        // NEW HOLDING
        // =====================================================

        var item = new StockHolding
        {
            PortfolioClientId = client.Id,
            PortfolioClient = client,
            UserId =
                userId,

            Symbol =
                symbol,

            Exchange =
                exchange,

            CompanyName =
                request.CompanyName?.Trim(),

            InstrumentKey =
                request.InstrumentKey?.Trim(),

            BuyingDate =
                request.BuyingDate,

            BuyingQuantity =
                request.BuyingQuantity,

            BuyingPrice =
                request.BuyingPrice
        };


        // =====================================================
        // MANUAL PURCHASE
        // =====================================================

        var newPurchase = new StockPurchase
        {
            UserId =
                userId,

            SerialNo =
                await GetNextSerialNo(userId),

            // Manual POST purchase
            ExcelSerialNo = null,

            // Purchase source
            ImportSource = "MANUAL",

            BuyingDate =
                request.BuyingDate,

            BuyingQuantity =
                request.BuyingQuantity,

            BuyingPrice =
                request.BuyingPrice,

            CreatedAtUtc =
                DateTime.UtcNow,

            StockHolding =
                item
        };


        item.Purchases.Add(
            newPurchase);

        db.StockHoldings.Add(
            item);


        await db.SaveChangesAsync();


        return CreatedAtAction(
            nameof(Get),
            new { id = item.Id },
            item.ToResponse() with { PortfolioClientId = item.PortfolioClientId });
    }


    // =========================================================
    // UPDATE HOLDING
    // =========================================================

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(
        int id, UpdateHoldingRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);

        var item = await Owned().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (item is null) return NotFound();

        var targetClientId = request.PortfolioClientId ?? item.PortfolioClientId;
        PortfolioClient? targetClient = null;
        if (targetClientId.HasValue)
        {
            targetClient = await db.PortfolioClients.SingleOrDefaultAsync(x =>
                x.Id == targetClientId.Value && x.UserId == userId, ct);
            if (targetClient is null)
                return BadRequest(new { message = "Invalid portfolio client." });
        }

        var error = ValidateHolding(request.BuyingQuantity, request.BuyingPrice);
        if (error is not null) return BadRequest(new { message = error });

        string symbol;
        try
        {
            symbol = TradingSymbols.Normalize(request.Symbol, request.Exchange)
                .Trim().ToUpperInvariant();
        }
        catch (MarketDataException ex) { return PriceError(ex); }
        var exchange = request.Exchange.Trim().ToUpperInvariant();

        if (item.Sales.Count > 0 || await db.StockSaleAllocations.AnyAsync(x =>
            x.StockPurchase.StockHoldingId == item.Id, ct))
            return Conflict(new { message = "This holding has selling history. FIFO reconciliation is required before editing or transferring it." });

        var matches = await Owned().Where(x =>
            x.Id != item.Id && x.PortfolioClientId == targetClientId &&
            x.Symbol.Trim().ToUpper() == symbol).ToListAsync(ct);
        if (matches.Count > 1)
            return Conflict(new { message = "The target client has duplicate holdings for this symbol." });
        var target = matches.SingleOrDefault();

        if (item.PortfolioClientId != targetClientId)
        {
            // Client-only transfer must not rewrite the original purchase lots.
            if (!string.Equals(item.Symbol.Trim(), symbol, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(item.Exchange.Trim(), exchange, StringComparison.OrdinalIgnoreCase) ||
                item.BuyingDate != request.BuyingDate ||
                item.BuyingQuantity != request.BuyingQuantity ||
                item.BuyingPrice != request.BuyingPrice)
                return BadRequest(new { message = "Change only the client when transferring a holding; keep the original buying details and exchange unchanged." });
            if (item.Purchases.Count == 0)
                return Conflict(new { message = "Purchase history is missing." });

            if (target is null)
            {
                item.PortfolioClientId = targetClientId;
                item.PortfolioClient = targetClient;
                item.UpdatedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return Ok(item.ToResponse() with { PortfolioClientId = item.PortfolioClientId });
            }

            if (target.Sales.Count > 0 || await db.StockSaleAllocations.AnyAsync(x =>
                x.StockPurchase.StockHoldingId == target.Id, ct))
                return Conflict(new { message = "Target holding has selling history. FIFO reconciliation is required before merging." });

            foreach (var lot in item.Purchases.ToList())
                lot.StockHolding = target;
            db.ChangeTracker.DetectChanges();
            HoldingAggregationService.Recalculate(target);
            target.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            db.StockHoldings.Remove(item);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Ok(target.ToResponse() with { PortfolioClientId = target.PortfolioClientId });
        }

        if (item.Purchases.Count > 1)
            return BadRequest(new { message = "This holding contains multiple buying transactions. Edit individual purchases separately." });
        if (target is not null)
            return Conflict(new { message = "This client already has a holding for this symbol." });

        if (item.Symbol != symbol || item.Exchange != exchange)
        {
            item.LatestTradePrice = null;
            item.LatestTradePriceTimeUtc = null;
            item.LatestTradePriceFetchedAtUtc = null;
            item.LatestClosingPrice = null;
            item.ClosingPriceDate = null;
            item.ClosingPriceSource = null;
            item.ClosingPriceFetchedAtUtc = null;
        }
        item.Symbol = symbol;
        item.Exchange = exchange;
        item.CompanyName = request.CompanyName?.Trim();
        item.InstrumentKey = request.InstrumentKey?.Trim();

        var purchase = item.Purchases.SingleOrDefault();
        if (purchase is null)
        {
            purchase = new StockPurchase
            {
                UserId = userId,
                StockHolding = item,
                SerialNo = await GetNextSerialNo(userId),
                ExcelSerialNo = null,
                ImportSource = "MANUAL"
            };
            item.Purchases.Add(purchase);
            db.StockPurchases.Add(purchase);
        }
        purchase.BuyingDate = request.BuyingDate;
        purchase.BuyingQuantity = request.BuyingQuantity;
        purchase.BuyingPrice = request.BuyingPrice;
        HoldingAggregationService.Recalculate(item);
        item.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Ok(item.ToResponse() with { PortfolioClientId = item.PortfolioClientId });
    }

    // =========================================================
    // DELETE HOLDING
    // =========================================================

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(
        int id)
    {
        var item = await Owned()
            .SingleOrDefaultAsync(
                x => x.Id == id);


        if (item is null)
        {
            return NotFound(
                new
                {
                    message =
                        "Holding not found."
                });
        }


        if (item.Sales.Count > 0)
        {
            db.StockSales.RemoveRange(
                item.Sales);
        }


        db.StockHoldings.Remove(
            item);


        await db.SaveChangesAsync();


        return Ok(
            new
            {
                message =
                    "Holding deleted successfully."
            });
    }


    // =========================================================
    // OLD EXCEL UPLOAD
    // =========================================================
    //
    // This endpoint is kept temporarily.
    //
    // Final frontend will NOT use this endpoint.
    //
    // =========================================================

    [HttpPost("import-excel")]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> ImportExcel(
        IFormFile? file,
        CancellationToken ct)
    {
        if (file is null)
        {
            return BadRequest(
                new
                {
                    message =
                        "Please select an Excel file."
                });
        }


        if (file.Length == 0)
        {
            return BadRequest(
                new
                {
                    message =
                        "The uploaded Excel file is empty."
                });
        }


        if (!Path.GetExtension(
                file.FileName)
            .Equals(
                ".xlsx",
                StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(
                new
                {
                    message =
                        "Only .xlsx Excel files are supported."
                });
        }


        try
        {
            await using var stream =
                file.OpenReadStream();


            var rows =
                excel.Read(stream);


            return Ok(
                await SyncExcelRows(
                    rows,
                    ct));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(
                new
                {
                    message =
                        ex.Message
                });
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(
                ex,
                "Excel import database update failed for user {UserId}",
                User.GetUserId());


            return Conflict(
                new
                {
                    message =
                        "Excel sync could not be completed because " +
                        "one or more records already exist. " +
                        "Please try again."
                });
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Excel import failed for user {UserId}",
                User.GetUserId());


            return StatusCode(
                500,
                new
                {
                    message =
                        "Excel import failed. Please try again."
                });
        }
    }


    // =========================================================
    // SYNC EXCEL FROM MASTER FILE
    // =========================================================

    [HttpPost("sync-excel")]
    public async Task<IActionResult> SyncExcel(
        CancellationToken ct)
    {
        try
        {
            // -------------------------------------------------
            // Download master Excel
            // -------------------------------------------------

            await using var excelStream =
                await oneDriveExcel
                    .DownloadExcelAsync(ct);


            // -------------------------------------------------
            // Read Excel
            // -------------------------------------------------

            var rows =
                excel.Read(excelStream);


            // -------------------------------------------------
            // Sync rows
            // -------------------------------------------------

            return Ok(
                await SyncExcelRows(
                    rows,
                    ct));
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(
                ex,
                "OneDrive Excel sync validation failed for user {UserId}",
                User.GetUserId());


            return BadRequest(
                new
                {
                    message =
                        ex.Message
                });
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(
                ex,
                "OneDrive Excel sync database update failed for user {UserId}",
                User.GetUserId());


            return Conflict(
                new
                {
                    message =
                        "Excel sync could not be completed because " +
                        "one or more records already exist. " +
                        "Please try the sync again."
                });
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "OneDrive Excel sync failed for user {UserId}",
                User.GetUserId());


            return StatusCode(
                500,
                new
                {
                    message =
                        "Excel sync failed while reading " +
                        "the OneDrive Excel file. Please try again."
                });
        }
    }


    // =========================================================
    // COMMON EXCEL SYNC LOGIC
    // =========================================================

    private async Task<object> SyncExcelRows(
        IReadOnlyList<ExcelPurchaseRow> rows,
        CancellationToken ct)
    {
        await using var transaction =
            await db.Database
                .BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);


        var userId =
            User.GetUserId();


        // =====================================================
        // GET ALREADY IMPORTED EXCEL SERIAL NUMBERS
        // =====================================================
        //
        // IMPORTANT:
        //
        // We DO NOT check SerialNo here.
        //
        // Only ExcelSerialNo identifies an Excel import.
        //
        // Manual purchases have:
        //
        //     ExcelSerialNo = null
        //
        // Therefore manual SerialNo cannot block Excel sync.
        //
        // =====================================================

        if (rows.GroupBy(x => x.SerialNo).Any(g => g.Count() > 1))
            throw new InvalidOperationException("Excel contains duplicate serial numbers.");

        // Validate all client codes BEFORE writing anything. No partial imports.
        var clientsByCode = (await db.PortfolioClients.AsNoTracking()
                .Where(x => x.UserId == userId)
                .ToListAsync(ct))
            .ToDictionary(x => x.ClientCode.Trim().ToUpperInvariant(),
                StringComparer.OrdinalIgnoreCase);

        foreach (var code in rows.Select(x => x.ClientCode.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!clientsByCode.ContainsKey(code))
                throw new InvalidOperationException(
                    $"Client Code '{code}' is not registered. Add it in User Details before syncing.");

        // Excel Serial No identifies one purchase across all clients.
        var previousImports = await db.StockPurchases
            .Include(x => x.StockHolding)
            .Where(x => x.UserId == userId && x.ExcelSerialNo.HasValue)
            .ToListAsync(ct);
        var importsBySerial = previousImports.ToDictionary(x => x.ExcelSerialNo!.Value);

        // Detect older imports created before ExcelSerialNo was introduced.
        // Never count the same purchase twice, or relabel MANUAL trades as Excel.
        var untaggedLegacyPurchases = await db.StockPurchases
            .Include(x => x.StockHolding)
            .Where(x => x.UserId == userId && !x.ExcelSerialNo.HasValue &&
                x.StockHolding.PortfolioClientId == null)
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            if (importsBySerial.ContainsKey(row.SerialNo)) continue;
            var candidates = untaggedLegacyPurchases.Where(p =>
                p.SerialNo == row.SerialNo &&
                p.StockHolding.Symbol == row.Symbol &&
                p.BuyingDate == row.BuyingDate &&
                p.BuyingQuantity == row.BuyingQuantity &&
                p.BuyingPrice == row.BuyingPrice).ToList();

            if (candidates.Count > 1 || candidates.Any(p =>
                    !string.Equals(p.ImportSource, "EXCEL", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(
                    $"Excel Serial {row.SerialNo} resembles an existing untagged/manual purchase. " +
                    "Review it before syncing to avoid duplicate buying transactions.");
            if (candidates.Count == 1)
            {
                // Original source positively identifies this older row as Excel.
                var previous = candidates[0];
                previous.ExcelSerialNo = row.SerialNo;
                importsBySerial.Add(row.SerialNo, previous);
            }
        }

        var existingExcelSerials = importsBySerial.Keys.ToHashSet();
        var movedSerials = new HashSet<int>();
        var affectedSources = new HashSet<StockHolding>();
        var reassignedPurchases = 0;
        var usedDisplaySerials = (await db.StockPurchases
            .Where(x => x.UserId == userId)
            .Select(x => x.SerialNo)
            .ToListAsync(ct)).ToHashSet();
        var nextDisplaySerial = usedDisplaySerials.Count == 0 ? 1 : usedDisplaySerials.Max() + 1;

        // Validate previously imported Excel rows before any reassignment.
        // These purchases are the authoritative ledger; never duplicate them.
        foreach (var row in rows)
        {
            if (!importsBySerial.TryGetValue(row.SerialNo, out var previous))
                continue;

            var oldHolding = previous.StockHolding;

            // Compare field by field and report the actual difference.
            // Do NOT silently overwrite an already imported purchase.
            var differences = new List<string>();
            if (!string.Equals(oldHolding.Symbol?.Trim(), row.Symbol?.Trim(),
                    StringComparison.OrdinalIgnoreCase))
                differences.Add($"Symbol (DB='{oldHolding.Symbol}', Excel='{row.Symbol}')");
            if (previous.BuyingDate != row.BuyingDate)
                differences.Add($"BuyingDate (DB={previous.BuyingDate:yyyy-MM-dd}, Excel={row.BuyingDate:yyyy-MM-dd})");
            if (previous.BuyingQuantity != row.BuyingQuantity)
                differences.Add($"BuyingQuantity (DB={previous.BuyingQuantity}, Excel={row.BuyingQuantity})");
            if (previous.BuyingPrice != row.BuyingPrice)
                differences.Add($"BuyingPrice (DB={previous.BuyingPrice}, Excel={row.BuyingPrice})");

            if (differences.Count > 0)
                throw new InvalidOperationException(
                    $"Excel Serial {row.SerialNo} differs: {string.Join("; ", differences)}. " +
                    "No purchase was changed. Verify the OneDrive Excel source and date format.");


        }

        // Client + Symbol identifies one holding regardless of the Excel exchange.
        // Market quote still uses the holding's existing exchange (first import wins).
        // This does NOT guarantee cross-exchange prices are equivalent.

        // =====================================================
        // LOAD EXISTING HOLDINGS + PURCHASES
        // =====================================================

        var existingHoldings =
            await db.StockHoldings
                .Include(x =>
                    x.Purchases)
                .Where(x =>
                    x.UserId == userId)
                .ToListAsync(ct);


        // Fail safely when older records already contain multiple holding rows
        // for the same client + symbol. They need a dedicated merge because
        // their sale history and price caches must be checked first.
        var duplicateGroup = existingHoldings
            .Where(x => x.PortfolioClientId.HasValue)
            .GroupBy(x => new { x.PortfolioClientId, Symbol = x.Symbol.Trim().ToUpperInvariant() })
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateGroup is not null)
            throw new InvalidOperationException(
                $"Existing holdings for client ID {duplicateGroup.Key.PortfolioClientId} " +
                $"and symbol '{duplicateGroup.Key.Symbol}' are split across multiple rows. " +
                "They must be merged safely before syncing (sale allocations may exist).");

        var imported = 0;
        var skipped = 0;
        var newlyCreatedHoldings = 0;
        var reconciledExistingPurchases = 0;

        // Migrate legacy holdings with recorded sales before the normal row-by-row sync.
        // Keep the original holding and sale IDs for the client identified by the
        // stored allocations. Move only other clients' unallocated purchase lots.
        // Do not replay or rewrite historical sales during an Excel import.
        var excelRowsBySerial = rows.ToDictionary(x => x.SerialNo);
        var legacySources = existingHoldings
            .Where(h => !h.PortfolioClientId.HasValue && h.Purchases.Any(p =>
                p.ExcelSerialNo.HasValue && excelRowsBySerial.ContainsKey(p.ExcelSerialNo.Value)))
            .ToList();

        foreach (var source in legacySources)
        {
            ct.ThrowIfCancellationRequested();

            var lots = source.Purchases.ToList();
            var lotIds = lots.Select(p => p.Id).ToList();
            var sourceSales = await db.StockSales
                .Where(s => s.StockHoldingId == source.Id)
                .ToListAsync(ct);
            var saleIds = sourceSales.Select(s => s.Id).ToList();
            var allocations = await db.StockSaleAllocations
                .Where(a => lotIds.Contains(a.StockPurchaseId) || saleIds.Contains(a.StockSaleId))
                .ToListAsync(ct);

            // The existing normal reconciliation handles holdings without sales.
            if (sourceSales.Count == 0 && allocations.Count == 0)
                continue;

            string label = $"Holding {source.Id} ({source.Symbol})";
            var lotsById = lots.ToDictionary(p => p.Id);
            var clientByLotId = new Dictionary<int, int>();

            // Never infer a client for a missing or manual purchase.
            foreach (var lot in lots)
            {
                if (lot.UserId != userId || !lot.ExcelSerialNo.HasValue ||
                    !excelRowsBySerial.TryGetValue(lot.ExcelSerialNo.Value, out var excelRow) ||
                    !importsBySerial.TryGetValue(excelRow.SerialNo, out var matchedLot) ||
                    matchedLot.Id != lot.Id ||
                    !string.Equals(lot.ImportSource, "EXCEL", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"{label}: every purchase must have a verified Excel client before migrating selling history.");
                }

                clientByLotId.Add(lot.Id, clientsByCode[excelRow.ClientCode.Trim()].Id);
            }

            // Reject orphaned/cross-holding allocations instead of changing history.
            if (sourceSales.Count == 0 || allocations.Any(a =>
                    !lotsById.ContainsKey(a.StockPurchaseId) || !saleIds.Contains(a.StockSaleId)))
            {
                throw new InvalidOperationException($"{label}: inconsistent sale allocation references.");
            }

            var saleClientIds = new HashSet<int>();
            foreach (var sale in sourceSales)
            {
                var parts = allocations.Where(a => a.StockSaleId == sale.Id).ToList();
                if (parts.Count == 0 || sale.SellingQuantity <= 0 ||
                    parts.Any(a => a.Quantity <= 0) ||
                    parts.Sum(a => a.Quantity) != sale.SellingQuantity)
                {
                    throw new InvalidOperationException(
                        $"{label}: sale {sale.Id} does not have complete FIFO allocations.");
                }

                foreach (var part in parts)
                {
                    var lot = lotsById[part.StockPurchaseId];
                    if (lot.BuyingDate > sale.SellingDate ||
                        part.BuyingDate != lot.BuyingDate || part.BuyingPrice != lot.BuyingPrice)
                    {
                        throw new InvalidOperationException(
                            $"{label}: sale {sale.Id} has inconsistent purchase dates or prices.");
                    }
                }

                var owners = parts.Select(a => clientByLotId[a.StockPurchaseId]).Distinct().ToList();
                if (owners.Count != 1)
                {
                    throw new InvalidOperationException(
                        $"{label}: sale {sale.Id} contains allocations from multiple clients. Reconcile that sale manually.");
                }
                saleClientIds.Add(owners[0]);
            }

            if (lots.Any(lot => lot.BuyingQuantity <= 0 || allocations
                    .Where(a => a.StockPurchaseId == lot.Id).Sum(a => a.Quantity) > lot.BuyingQuantity))
            {
                throw new InvalidOperationException($"{label}: allocated quantity exceeds a purchase quantity.");
            }

            // This migration intentionally keeps all historical sales on their
            // original holding. If different sales belong to different clients,
            // they need a separate verified sale migration, not an implicit split.
            if (saleClientIds.Count != 1)
                throw new InvalidOperationException($"{label}: historical sales belong to different clients. Reconcile them manually.");

            int retainedClientId = saleClientIds.Single();
            string symbol = source.Symbol.Trim().ToUpperInvariant();

            if (existingHoldings.Any(h => h != source && h.PortfolioClientId == retainedClientId &&
                    string.Equals(h.Symbol.Trim(), symbol, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"{label}: a holding already exists for the client that owns its selling history. Merge the historical holdings separately.");
            }

            source.PortfolioClientId = retainedClientId;
            source.UpdatedAtUtc = DateTime.UtcNow;

            foreach (var group in lots.GroupBy(lot => clientByLotId[lot.Id]))
            {
                if (group.Key == retainedClientId)
                    continue;

                // Every allocated lot must remain with the original sales.
                if (group.Any(lot => allocations.Any(a => a.StockPurchaseId == lot.Id)))
                    throw new InvalidOperationException($"{label}: cannot move an allocated purchase to a different client.");

                var target = existingHoldings.SingleOrDefault(h => h != source &&
                    h.PortfolioClientId == group.Key &&
                    string.Equals(h.Symbol.Trim(), symbol, StringComparison.OrdinalIgnoreCase));

                if (target is not null && target.Id != 0 &&
                    (await db.StockSales.AnyAsync(s => s.StockHoldingId == target.Id, ct) ||
                     await db.StockSaleAllocations.AnyAsync(a => a.StockPurchase.StockHoldingId == target.Id, ct)))
                {
                    throw new InvalidOperationException(
                        $"{label}: destination holding {target.Id} has selling history. Reconcile before merging.");
                }

                if (target is null)
                {
                    var firstLot = group.OrderBy(p => p.BuyingDate).ThenBy(p => p.SerialNo).ThenBy(p => p.Id).First();
                    var firstRow = excelRowsBySerial[firstLot.ExcelSerialNo!.Value];
                    target = new StockHolding
                    {
                        UserId = userId,
                        PortfolioClientId = group.Key,
                        Symbol = symbol,
                        Exchange = firstRow.Exchange,
                        CompanyName = source.CompanyName ?? firstRow.CompanyName,
                        InstrumentKey = firstRow.InstrumentKey ??
                            (string.Equals(source.Exchange, firstRow.Exchange, StringComparison.OrdinalIgnoreCase)
                                ? source.InstrumentKey : null),
                        BuyingDate = firstLot.BuyingDate,
                        BuyingQuantity = 0m,
                        BuyingPrice = 0m,
                        CreatedAtUtc = DateTime.UtcNow,
                        UpdatedAtUtc = DateTime.UtcNow
                    };
                    db.StockHoldings.Add(target);
                    existingHoldings.Add(target);
                    newlyCreatedHoldings++;
                }

                foreach (var lot in group)
                    lot.StockHolding = target;

                db.ChangeTracker.DetectChanges();
                HoldingAggregationService.Recalculate(target);
                target.UpdatedAtUtc = DateTime.UtcNow;
            }

            db.ChangeTracker.DetectChanges();
            HoldingAggregationService.Recalculate(source);
            source.UpdatedAtUtc = DateTime.UtcNow;

            foreach (var lot in lots)
            {
                movedSerials.Add(lot.ExcelSerialNo!.Value);
                reconciledExistingPurchases++;
            }
        }

        // Reconcile historical rows and client changes for existing Excel purchases.
        // Remaining individual reassignments must have no selling history.
        // Legacy holdings with verifiable sales were handled above.
        // Manual purchases without ExcelSerialNo stay unassigned; never guess.
        foreach (var row in rows)
        {
            if (!importsBySerial.TryGetValue(row.SerialNo, out var purchase)) continue;
            var oldHolding = purchase.StockHolding;
            int clientId = clientsByCode[row.ClientCode.Trim()].Id;
            if (oldHolding.PortfolioClientId == clientId) continue;
            var wasLegacy = !oldHolding.PortfolioClientId.HasValue;

            if (await db.StockSales.AnyAsync(x => x.StockHoldingId == oldHolding.Id, ct) ||
                await db.StockSaleAllocations.AnyAsync(x => x.StockPurchase.StockHoldingId == oldHolding.Id, ct))
                throw new InvalidOperationException(
                    $"Excel Serial {row.SerialNo} is in a holding with selling history. " +
                    "FIFO sale allocations require manual client-by-client migration.");

            var target = existingHoldings.SingleOrDefault(x =>
                x.PortfolioClientId == clientId &&
                string.Equals(x.Symbol.Trim(), row.Symbol.Trim(), StringComparison.OrdinalIgnoreCase));

            if (target is null)
            {
                target = new StockHolding
                {
                    UserId = userId,
                    PortfolioClientId = clientId,
                    Symbol = row.Symbol.Trim().ToUpperInvariant(),
                    Exchange = row.Exchange,
                    CompanyName = oldHolding.CompanyName ?? row.CompanyName,
                    InstrumentKey = row.InstrumentKey,
                    BuyingDate = row.BuyingDate,
                    BuyingQuantity = 0m,
                    BuyingPrice = 0m,
                    CreatedAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                };
                db.StockHoldings.Add(target);
                existingHoldings.Add(target);
                newlyCreatedHoldings++;
            }

            if (target.Id != 0 &&
                (await db.StockSales.AnyAsync(x => x.StockHoldingId == target.Id, ct) ||
                 await db.StockSaleAllocations.AnyAsync(x => x.StockPurchase.StockHoldingId == target.Id, ct)))
                throw new InvalidOperationException(
                    $"Excel Serial {row.SerialNo} cannot be moved: target holding has selling history.");

            purchase.StockHolding = target;
            db.ChangeTracker.DetectChanges();
            affectedSources.Add(oldHolding);
            movedSerials.Add(row.SerialNo);
            HoldingAggregationService.Recalculate(target);
            target.UpdatedAtUtc = DateTime.UtcNow;
            if (oldHolding.Purchases.Count > 0)
            {
                HoldingAggregationService.Recalculate(oldHolding);
                oldHolding.UpdatedAtUtc = DateTime.UtcNow;
            }
            if (wasLegacy) reconciledExistingPurchases++;
            else reassignedPurchases++;
        }


        // =====================================================
        // PROCESS EXCEL ROWS
        // =====================================================

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();


            // =================================================
            // EXCEL SERIAL ALREADY IMPORTED
            // =================================================

            if (existingExcelSerials.Contains(
                    row.SerialNo))
            {
                if (!movedSerials.Contains(row.SerialNo)) skipped++;

                continue;
            }


            // =================================================
            // FIND SAME HOLDING
            // =================================================
            //
            // Same Client + Symbol = same holding; exchange is not a grouping key
            //
            // =================================================

            var holding =
                existingHoldings
                    .SingleOrDefault(
                        x =>
                            x.PortfolioClientId == clientsByCode[row.ClientCode.Trim()].Id &&
                             string.Equals(x.Symbol.Trim(), row.Symbol.Trim(), StringComparison.OrdinalIgnoreCase));


            // =================================================
            // CREATE NEW HOLDING
            // =================================================

            if (holding is null)
            {
                holding = new StockHolding
                {
                    PortfolioClientId = clientsByCode[row.ClientCode.Trim()].Id,
                    UserId =
                        userId,

                    Symbol =
                        row.Symbol.Trim().ToUpperInvariant(),

                    Exchange =
                        row.Exchange,

                    CompanyName =
                        row.CompanyName,

                    InstrumentKey =
                        row.InstrumentKey,

                    BuyingDate =
                        row.BuyingDate,

                    BuyingQuantity =
                        0m,

                    BuyingPrice =
                        0m,

                    CreatedAtUtc =
                        DateTime.UtcNow,

                    UpdatedAtUtc =
                        DateTime.UtcNow
                };


                db.StockHoldings.Add(
                    holding);


                existingHoldings.Add(
                    holding);


                newlyCreatedHoldings++;
            }
            else
            {
                // -------------------------------------------------
                // Excel doesn't contain Company Name.
                //
                // Therefore don't overwrite an existing name.
                // -------------------------------------------------

                if (
                    string.IsNullOrWhiteSpace(
                        holding.CompanyName))
                {
                    holding.CompanyName =
                        row.CompanyName;
                }
            }


            // =================================================
            // CREATE PURCHASE HISTORY
            // =================================================

            // Reserve unique display serial. Keep Excel serial separately.
            var displaySerial = row.SerialNo;
            if (!usedDisplaySerials.Add(displaySerial))
            {
                while (!usedDisplaySerials.Add(nextDisplaySerial)) nextDisplaySerial++;
                displaySerial = nextDisplaySerial++;
            }

            var purchase = new StockPurchase
            {
                UserId =
                    userId,

                // -------------------------------------------------
                // Display / internal serial
                // -------------------------------------------------

                SerialNo =
                    displaySerial,

                // -------------------------------------------------
                // Excel sync identifier
                // -------------------------------------------------

                ExcelSerialNo =
                    row.SerialNo,

                // -------------------------------------------------
                // Purchase source
                // -------------------------------------------------

                ImportSource =
                    "EXCEL",

                BuyingDate =
                    row.BuyingDate,

                BuyingQuantity =
                    row.BuyingQuantity,

                BuyingPrice =
                    row.BuyingPrice,

                CreatedAtUtc =
                    DateTime.UtcNow,

                StockHolding =
                    holding
            };


            holding.Purchases.Add(
                purchase);

            db.StockPurchases.Add(
                purchase);


            // =================================================
            // RECALCULATE HOLDING
            // =================================================

            HoldingAggregationService
                .Recalculate(
                    holding);


            // -------------------------------------------------
            // Remember this Excel Serial in current sync
            // -------------------------------------------------

            existingExcelSerials.Add(
                row.SerialNo);


            imported++;
        }


        // Persist foreign-key moves before deleting empty source holdings.
        await db.SaveChangesAsync(ct);
        var removedEmptyHoldings = 0;
        foreach (var source in affectedSources)
        {
            if (source.Purchases.Count == 0)
            {
                db.StockHoldings.Remove(source);
                removedEmptyHoldings++;
            }
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new
        {
            message = $"Excel sync completed. {imported} imported, {reassignedPurchases} reassigned.",
            imported,
            reconciledExistingPurchases,
            reassignedPurchases,
            removedEmptyHoldings,
            skipped,
            newlyCreatedHoldings,
            totalRowsRead = rows.Count
        };
    }


    // =========================================================
    // SYNC SINGLE STOCK CLOSE
    // =========================================================

    [HttpPost("{id:int}/sync-close")]
    public async Task<IActionResult> SyncClose(
        int id,
        [FromQuery] DateOnly? date,
        CancellationToken ct)
    {
        try
        {
            var result =
                await prices.GetAsync(
                    User.GetUserId(),
                    date,
                    true,
                    id,
                    ct);


            return result.Items.Count == 0
                ? NotFound()
                : Ok(result.Items[0]);
        }
        catch (MarketDataException ex)
        {
            return PriceError(ex);
        }
    }


    // =========================================================
    // SYNC ALL CLOSES
    // =========================================================

    [HttpPost("sync-all-closes")]
    public async Task<IActionResult> SyncAll(
        [FromQuery] DateOnly? date,
        CancellationToken ct)
    {
        try
        {
            return Ok(
                await prices.GetAsync(
                    User.GetUserId(),
                    date,
                    true,
                    null,
                    ct));
        }
        catch (MarketDataException ex)
        {
            return PriceError(ex);
        }
    }


    // =========================================================
    // GET NEXT SERIAL NUMBER
    // =========================================================

    private async Task<int> GetNextSerialNo(
        int userId)
    {
        var max =
            await db.StockPurchases
                .Where(x =>
                    x.UserId == userId)
                .Select(x =>
                    (int?)x.SerialNo)
                .MaxAsync() ?? 0;


        return Math.Max(
            0,
            max) + 1;
    }


    // =========================================================
    // PRICE ERROR
    // =========================================================

    private BadRequestObjectResult PriceError(
        MarketDataException ex)
    {
        return BadRequest(
            new
            {
                code =
                    ex.Code,

                message =
                    ex.Message
            });
    }


    // =========================================================
    // OWNED HOLDINGS
    // =========================================================

    private IQueryable<StockHolding> Owned()
    {
        return db.StockHoldings
            .Include(x => x.PortfolioClient)
            .Include(x =>
                x.Sales)
                .ThenInclude(x => x.Allocations)
            .Include(x =>
                x.Purchases)
            .Where(x =>
                x.UserId ==
                    User.GetUserId());
    }


    // =========================================================
    // VALIDATE HOLDING
    // =========================================================

    private static string? ValidateHolding(
        decimal qty,
        decimal price)
    {
        return qty <= 0
            ? "Buying quantity must be greater than zero."
            : price <= 0
                ? "Buying price must be greater than zero."
                : null;
    }
}