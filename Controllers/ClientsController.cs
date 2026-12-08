
using System.Data;
using System.Globalization;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StockPortfolio.Api.Data;
using StockPortfolio.Api.Helpers;
using StockPortfolio.Api.Models;

namespace StockPortfolio.Api.Controllers;

public sealed record ClientUpsertRequest(
    string? ClientCode = null,
    string? Name = null,
    string? MobileNumber = null,
    string? Email = null,
    string? Location = null,
    DateOnly? ClientSince = null
);

public sealed record ClientPurchaseRequest(
    string Symbol,
    DateOnly BuyingDate,
    decimal Quantity,
    decimal BuyPrice,
    int? SerialNo = null
);

public sealed record ClientSellRequest(
    string Symbol,
    DateOnly SellingDate,
    decimal Quantity,
    decimal SalePrice
);

[ApiController]
[Authorize]
[Route("api/clients")]
public sealed class ClientsController(AppDbContext db)
    : ControllerBase
{
    private int OwnerId => User.GetUserId();

    private static string NormalizeCode(string? value) =>
        (value ?? "").Trim().ToUpperInvariant();

    private static string NormalizeSymbol(string? value) =>
        (value ?? "").Trim().ToUpperInvariant();

    // IST timezone
    private static readonly TimeZoneInfo IndiaTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById(
            OperatingSystem.IsWindows()
                ? "India Standard Time"
                : "Asia/Kolkata"
        );

    private static DateTime CurrentIst() =>
        TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.UtcNow,
            IndiaTimeZone
        );

    private static string? OptionalTrim(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();

    private static string GenerateClientCode() =>
        "CL" + Guid.NewGuid()
            .ToString("N")[..12]
            .ToUpperInvariant();

    private static object ClientDetails(PortfolioClient c) => new
    {
        c.Id,
        c.ClientCode,
        c.Name,
        c.MobileNumber,
        c.Email,
        c.Location,
        c.ClientSince,
        c.CreatedAtIst
    };

    // =====================================================
    // GET ALL CLIENTS
    // =====================================================

    [HttpGet]
    public async Task<IActionResult> GetClients(
        CancellationToken ct)
    {
        var clients = await db.PortfolioClients
            .AsNoTracking()
            .Where(c => c.UserId == OwnerId)
            .OrderBy(c => c.ClientCode)
            .Select(c => new
            {
                c.Id,
                c.ClientCode,
                c.Name,
                c.MobileNumber,
                c.Email,
                c.Location,
                c.ClientSince,
                c.CreatedAtIst
            })
            .ToListAsync(ct);

        return Ok(clients);
    }

    // =====================================================
    // CREATE CLIENT
    // =====================================================

    [HttpPost]
    public async Task<IActionResult> CreateClient(
        [FromBody] ClientUpsertRequest request,
        CancellationToken ct)
    {
        var code = NormalizeCode(request.ClientCode);

        if (code.Length == 0)
            code = GenerateClientCode();

        var name = OptionalTrim(request.Name);
        var mobile = OptionalTrim(request.MobileNumber);
        var email = OptionalTrim(request.Email);
        var location = OptionalTrim(request.Location);

        if (code.Length > 40 ||
            name?.Length > 150 ||
            mobile?.Length > 30 ||
            email?.Length > 180 ||
            location?.Length > 200)
        {
            return BadRequest(new
            {
                message = "Client details exceed allowed length."
            });
        }

        bool exists = await db.PortfolioClients
            .AnyAsync(x =>
                x.UserId == OwnerId &&
                x.ClientCode == code,
                ct);

        if (exists)
        {
            return Conflict(new
            {
                message = "Client code already exists."
            });
        }

        var client = new PortfolioClient
        {
            UserId = OwnerId,
            ClientCode = code,
            Name = name,
            MobileNumber = mobile,
            Email = email,
            Location = location,
            ClientSince = request.ClientSince,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedAtIst = CurrentIst()
        };

        db.PortfolioClients.Add(client);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Conflict(new
            {
                message =
                    "Client code already exists or database constraint failed."
            });
        }

        return CreatedAtAction(
            nameof(GetClientPortfolio),
            new { code = client.ClientCode },
            ClientDetails(client)
        );
    }

    // =====================================================
    // UPDATE CLIENT
    // =====================================================

    [HttpPut("{code}")]
    public async Task<IActionResult> UpdateClient(
        string code,
        [FromBody] ClientUpsertRequest request,
        CancellationToken ct)
    {
        // Client code cannot be changed
        if (!string.IsNullOrWhiteSpace(request.ClientCode) &&
            NormalizeCode(code) != NormalizeCode(request.ClientCode))
        {
            return BadRequest(new
            {
                message = "ClientCode cannot be changed."
            });
        }

        var client = await Client(code, ct);

        if (client == null)
        {
            return NotFound(new
            {
                message = "Client code not found."
            });
        }

        var name = OptionalTrim(request.Name);
        var mobile = OptionalTrim(request.MobileNumber);
        var email = OptionalTrim(request.Email);
        var location = OptionalTrim(request.Location);

        if (name?.Length > 150 ||
            mobile?.Length > 30 ||
            email?.Length > 180 ||
            location?.Length > 200)
        {
            return BadRequest(new
            {
                message = "Client details exceed allowed length."
            });
        }

        // PUT replaces all optional details
        client.Name = name;
        client.MobileNumber = mobile;
        client.Email = email;
        client.Location = location;
        client.ClientSince = request.ClientSince;

        await db.SaveChangesAsync(ct);

        return Ok(ClientDetails(client));
    }

    // =====================================================
    // ADD STOCK PURCHASE
    // =====================================================

    [HttpPost("{code}/purchases")]
    public async Task<IActionResult> AddPurchase(
        string code,
        ClientPurchaseRequest request,
        CancellationToken ct)
    {
        var client = await Client(code, ct);

        if (client is null)
            return NotFound(new
            {
                message = "Client code not found."
            });

        var symbol = NormalizeSymbol(request.Symbol);

        if (symbol.Length is < 1 or > 30 ||
            request.Quantity <= 0 ||
            request.BuyPrice <= 0 ||
            request.BuyingDate == default ||
            request.SerialNo is <= 0)
        {
            return BadRequest(new
            {
                message =
                    "Valid symbol, buying date, positive quantity/price and optional positive serial are required."
            });
        }

        await using var tx =
            await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, ct);

        int serial = request.SerialNo ??
            ((await db.ClientStockPurchases
                .Where(x => x.UserId == OwnerId)
                .MaxAsync(x => (int?)x.SerialNo, ct)
                ?? 0) + 1);

        if (await db.ClientStockPurchases.AnyAsync(
            x => x.UserId == OwnerId &&
                 x.SerialNo == serial, ct))
        {
            return Conflict(new
            {
                message =
                    $"Serial {serial} already belongs to a purchase."
            });
        }

        var lastSale = await db.ClientStockSales
            .Where(x =>
                x.PortfolioClientId == client.Id &&
                x.Symbol == symbol)
            .MaxAsync(x => (DateOnly?)x.SellingDate, ct);

        if (lastSale.HasValue &&
            request.BuyingDate <= lastSale.Value)
        {
            return Conflict(new
            {
                message =
                    "A backdated purchase would change existing FIFO allocations. Buying date must be after the latest sale date."
            });
        }

        var purchase = new ClientStockPurchase
        {
            UserId = OwnerId,
            PortfolioClientId = client.Id,
            Symbol = symbol,
            BuyingDate = request.BuyingDate,
            Quantity = request.Quantity,
            BuyPrice = request.BuyPrice,
            SerialNo = serial,
            ImportedFromExcel = false
        };

        db.ClientStockPurchases.Add(purchase);

        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Conflict(new
            {
                message =
                    "Purchase could not be saved; check serial uniqueness."
            });
        }

        return Ok(new
        {
            message = "Purchase saved",
            client.ClientCode,
            client.Name,
            purchaseId = purchase.Id,
            purchase.SerialNo,
            purchase.Symbol,
            purchase.BuyingDate,
            purchase.Quantity,
            purchase.BuyPrice
        });
    }

    // =====================================================
    // SELL STOCK USING FIFO
    // =====================================================

    [HttpPost("{code}/sales")]
    public async Task<IActionResult> Sell(
        string code,
        ClientSellRequest request,
        CancellationToken ct)
    {
        var client = await Client(code, ct);

        if (client is null)
            return NotFound(new
            {
                message = "Client code not found."
            });

        string symbol = NormalizeSymbol(request.Symbol);

        if (symbol.Length is < 1 or > 30 ||
            request.SellingDate == default ||
            request.Quantity <= 0 ||
            request.SalePrice <= 0)
        {
            return BadRequest(new
            {
                message =
                    "Symbol, selling date, positive quantity and price are required."
            });
        }

        await using var tx =
            await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, ct);

        var latestSaleDate = await db.ClientStockSales
            .Where(s =>
                s.PortfolioClientId == client.Id &&
                s.Symbol == symbol)
            .MaxAsync(s => (DateOnly?)s.SellingDate, ct);

        if (latestSaleDate.HasValue &&
            request.SellingDate < latestSaleDate.Value)
        {
            return Conflict(new
            {
                message =
                    "Backdated sale is not allowed after a later sale for this client and stock."
            });
        }

        // FIFO: oldest buying date, then smallest serial
        var lots = await db.ClientStockPurchases
            .Where(p =>
                p.PortfolioClientId == client.Id &&
                p.Symbol == symbol &&
                p.BuyingDate <= request.SellingDate)
            .OrderBy(p => p.BuyingDate)
            .ThenBy(p => p.SerialNo)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        var ids = lots.Select(p => p.Id).ToList();

        var consumed = await db.ClientStockSaleAllocations
            .AsNoTracking()
            .Where(a => ids.Contains(a.ClientStockPurchaseId))
            .GroupBy(a => a.ClientStockPurchaseId)
            .Select(g => new
            {
                PurchaseId = g.Key,
                Used = g.Sum(a => a.Quantity)
            })
            .ToDictionaryAsync(
                x => x.PurchaseId,
                x => x.Used,
                ct);

        var available = lots.Sum(p =>
            p.Quantity - consumed.GetValueOrDefault(p.Id));

        if (available < request.Quantity)
        {
            return Conflict(new
            {
                message =
                    "Insufficient client-specific quantity available on selling date.",
                availableQuantity = available
            });
        }

        var sale = new ClientStockSale
        {
            UserId = OwnerId,
            PortfolioClientId = client.Id,
            Symbol = symbol,
            SellingDate = request.SellingDate,
            Quantity = request.Quantity,
            SalePrice = request.SalePrice
        };

        decimal remaining = request.Quantity;
        decimal cost = 0;

        var details = new List<object>();

        foreach (var lot in lots)
        {
            if (remaining == 0)
                break;

            decimal free =
                lot.Quantity -
                consumed.GetValueOrDefault(lot.Id);

            if (free <= 0)
                continue;

            decimal qty = Math.Min(free, remaining);

            sale.Allocations.Add(
                new ClientStockSaleAllocation
                {
                    Purchase = lot,
                    Quantity = qty,
                    BuyingDate = lot.BuyingDate,
                    BuyPrice = lot.BuyPrice
                });

            cost += qty * lot.BuyPrice;
            remaining -= qty;

            details.Add(new
            {
                purchaseId = lot.Id,
                lot.SerialNo,
                lot.BuyingDate,
                quantity = qty,
                lot.BuyPrice,
                cost = qty * lot.BuyPrice,
                holdingDays =
                    request.SellingDate.DayNumber -
                    lot.BuyingDate.DayNumber
            });
        }

        db.ClientStockSales.Add(sale);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Ok(new
        {
            saleId = sale.Id,
            client.ClientCode,
            client.Name,
            symbol,
            request.SellingDate,
            request.Quantity,
            request.SalePrice,
            saleValue = request.Quantity * request.SalePrice,
            buyValue = cost,
            realizedProfitLoss =
                request.Quantity * request.SalePrice - cost,
            fifoAllocations = details
        });
    }

    // =====================================================
    // PURCHASE HISTORY
    // =====================================================

    [HttpGet("{code}/purchases")]
    public async Task<IActionResult> GetPurchases(
        string code,
        CancellationToken ct)
    {
        var client = await Client(code, ct);

        if (client is null)
            return NotFound();

        var purchases = await db.ClientStockPurchases
            .AsNoTracking()
            .Where(x => x.PortfolioClientId == client.Id)
            .OrderBy(x => x.BuyingDate)
            .ThenBy(x => x.SerialNo)
            .Select(x => new
            {
                x.Id,
                x.SerialNo,
                x.Symbol,
                x.BuyingDate,
                x.Quantity,
                x.BuyPrice,
                x.ImportedFromExcel,
                SoldQuantity =
                    x.Allocations.Sum(a => (decimal?)a.Quantity)
                    ?? 0m
            })
            .ToListAsync(ct);

        return Ok(new
        {
            client.ClientCode,
            client.Name,
            purchases
        });
    }

    // =====================================================
    // SALES HISTORY
    // =====================================================

    [HttpGet("{code}/sales")]
    public async Task<IActionResult> GetSales(
        string code,
        CancellationToken ct)
    {
        var client = await Client(code, ct);

        if (client is null)
            return NotFound();

        var sales = await db.ClientStockSales
            .AsNoTracking()
            .Where(x => x.PortfolioClientId == client.Id)
            .Include(x => x.Allocations)
            .ThenInclude(x => x.Purchase)
            .OrderByDescending(x => x.SellingDate)
            .ThenByDescending(x => x.Id)
            .ToListAsync(ct);

        return Ok(new
        {
            client.ClientCode,
            client.Name,
            sales = sales.Select(s => new
            {
                s.Id,
                s.Symbol,
                s.SellingDate,
                s.Quantity,
                s.SalePrice,

                SaleValue = s.Quantity * s.SalePrice,

                BuyValue = s.Allocations.Sum(
                    a => a.Quantity * a.BuyPrice),

                RealizedProfitLoss =
                    s.Quantity * s.SalePrice -
                    s.Allocations.Sum(
                        a => a.Quantity * a.BuyPrice),

                FifoAllocations = s.Allocations
                    .OrderBy(a => a.BuyingDate)
                    .ThenBy(a => a.Purchase.SerialNo)
                    .Select(a => new
                    {
                        a.ClientStockPurchaseId,
                        a.Purchase.SerialNo,
                        a.BuyingDate,
                        a.Quantity,
                        a.BuyPrice,
                        Cost = a.Quantity * a.BuyPrice
                    })
            })
        });
    }

    // =====================================================
    // CLIENT PORTFOLIO
    // =====================================================

    [HttpGet("{code}/portfolio")]
    public async Task<IActionResult> GetClientPortfolio(
        string code,
        CancellationToken ct)
    {
        var client = await Client(code, ct);

        if (client is null)
        {
            return NotFound(new
            {
                message = "Client code not found."
            });
        }

        var result = await BuildPortfolio(
            new[] { client },
            ct);

        return Ok(result.Single());
    }

    // =====================================================
    // ALL CLIENTS OVERVIEW
    // =====================================================

    [HttpGet("overview")]
    public async Task<IActionResult> Overview(
        CancellationToken ct)
    {
        var clients = await db.PortfolioClients
            .AsNoTracking()
            .Where(c => c.UserId == OwnerId)
            .OrderBy(c => c.ClientCode)
            .ToListAsync(ct);

        var portfolio = await BuildPortfolio(clients, ct);

        return Ok(new
        {
            Clients = portfolio,

            TotalInvestedCost =
                portfolio.Sum(c => c.RemainingCost),

            TotalRealizedProfitLoss =
                portfolio.Sum(c => c.RealizedProfitLoss),

            TotalCurrentValue =
                portfolio.All(c => c.ValuationComplete)
                    ? portfolio.Sum(c => c.CurrentValue ?? 0m)
                    : (decimal?)null,

            TotalUnrealizedProfitLoss =
                portfolio.All(c => c.ValuationComplete)
                    ? portfolio.Sum(c => c.UnrealizedProfitLoss ?? 0m)
                    : (decimal?)null
        });
    }

    // =====================================================
    // PORTFOLIO RESPONSE MODELS
    // =====================================================

    private sealed record StockSummary(
        string Symbol,
        decimal PurchasedQuantity,
        decimal SoldQuantity,
        decimal RemainingQuantity,
        decimal RemainingCost,
        decimal RealizedProfitLoss,
        decimal? LatestClosingPrice,
        DateOnly? PriceDate,
        decimal? CurrentValue,
        decimal? UnrealizedProfitLoss
    );

    private sealed record PortfolioSummary(
        string ClientCode,
        string? ClientName,
        string? MobileNumber,
        string? Email,
        string? Location,
        DateOnly? ClientSince,
        DateTime? CreatedAtIst,
        decimal RemainingCost,
        decimal RealizedProfitLoss,
        decimal? CurrentValue,
        decimal? UnrealizedProfitLoss,
        bool ValuationComplete,
        IReadOnlyList<StockSummary> Stocks
    );

    // =====================================================
    // BUILD PORTFOLIO
    // =====================================================

    private async Task<List<PortfolioSummary>> BuildPortfolio(
        IReadOnlyList<PortfolioClient> clients,
        CancellationToken ct)
    {
        var clientIds = clients.Select(c => c.Id).ToArray();

        var purchases = await db.ClientStockPurchases
            .AsNoTracking()
            .Where(x => clientIds.Contains(x.PortfolioClientId))
            .Include(x => x.Allocations)
            .ThenInclude(x => x.Sale)
            .ToListAsync(ct);

        var sales = await db.ClientStockSales
            .AsNoTracking()
            .Where(x => clientIds.Contains(x.PortfolioClientId))
            .Include(x => x.Allocations)
            .ToListAsync(ct);

        var symbols = purchases
            .Select(p => p.Symbol)
            .Distinct()
            .ToList();

        // Ownership/FIFO does not depend on exchange.
        var closes = await db.StockClosingPrices
            .AsNoTracking()
            .Where(p => symbols.Contains(p.Symbol))
            .ToListAsync(ct);

        var latest = closes
            .GroupBy(p => p.Symbol)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(p => p.PriceDate)
                      .ThenBy(p => p.Exchange)
                      .First());

        var result = new List<PortfolioSummary>();

        foreach (var client in clients)
        {
            var stocks = new List<StockSummary>();

            foreach (var group in purchases
                .Where(p => p.PortfolioClientId == client.Id)
                .GroupBy(p => p.Symbol)
                .OrderBy(g => g.Key))
            {
                var lots = group.ToList();

                decimal bought = lots.Sum(p => p.Quantity);

                decimal sold = lots.Sum(p =>
                    p.Allocations.Sum(a => a.Quantity));

                decimal remainingCost = lots.Sum(p =>
                    (p.Quantity -
                     p.Allocations.Sum(a => a.Quantity))
                    * p.BuyPrice);

                var symbolSales = sales
                    .Where(s =>
                        s.PortfolioClientId == client.Id &&
                        s.Symbol == group.Key)
                    .ToList();

                decimal realized = symbolSales.Sum(s =>
                    s.Quantity * s.SalePrice -
                    s.Allocations.Sum(
                        a => a.Quantity * a.BuyPrice));

                latest.TryGetValue(
                    group.Key,
                    out var price);

                decimal? marketValue = price is not null
                    ? (bought - sold) * price.ClosingPrice
                    : null;

                stocks.Add(new StockSummary(
                    group.Key,
                    bought,
                    sold,
                    bought - sold,
                    remainingCost,
                    realized,
                    price?.ClosingPrice,
                    price?.PriceDate,
                    marketValue,
                    marketValue - remainingCost
                ));
            }

            bool complete = stocks.All(s =>
                s.RemainingQuantity == 0 ||
                s.CurrentValue.HasValue);

            result.Add(new PortfolioSummary(
                client.ClientCode,
                client.Name,
                client.MobileNumber,
                client.Email,
                client.Location,
                client.ClientSince,
                client.CreatedAtIst,

                stocks.Sum(s => s.RemainingCost),

                stocks.Sum(s => s.RealizedProfitLoss),

                complete
                    ? stocks.Sum(s => s.CurrentValue ?? 0m)
                    : null,

                complete
                    ? stocks.Sum(s => s.UnrealizedProfitLoss ?? 0m)
                    : null,

                complete,
                stocks
            ));
        }

        return result;
    }

    // =====================================================
    // EXCEL IMPORT
    // =====================================================

    [HttpPost("import-excel")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> ImportExcel(
        IFormFile file,
        CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new
            {
                message = "Excel file required."
            });

        if (file.Length > 20_000_000)
            return BadRequest(new
            {
                message = "File too large (20 MB max)."
            });

        var records =
            new List<(
                int Row,
                int Serial,
                string Code,
                string Symbol,
                DateOnly Date,
                decimal Qty,
                decimal Price
            )>();

        try
        {
            using var stream = file.OpenReadStream();
            using var workbook = new XLWorkbook(stream);

            var ws = workbook.Worksheets.FirstOrDefault()
                ?? throw new InvalidOperationException(
                    "No worksheet found.");

            var headerRow = ws.FirstRowUsed()
                ?? throw new InvalidOperationException(
                    "Empty worksheet.");

            var headers = headerRow.CellsUsed()
                .ToDictionary(
                    c => c.GetString()
                          .Trim()
                          .ToUpperInvariant()
                          .Replace(" ", ""),
                    c => c.Address.ColumnNumber);

            int Column(params string[] names)
            {
                foreach (var n in names)
                {
                    if (headers.TryGetValue(n, out int col))
                        return col;
                }

                throw new InvalidOperationException(
                    "Missing required Excel column: " + names[0]);
            }

            int sn = Column(
                "SERIALNO", "SERIALNUMBER", "SRNO");

            int cc = Column(
                "CLIENTCODE", "CLIENTID");

            int sym = Column(
                "SYMBOL", "STOCKSYMBOL");

            int day = Column(
                "BUYINGDATE", "BUYDATE", "PURCHASEDATE");

            int qty = Column(
                "QUANTITY", "QTY");

            int price = Column(
                "BUYPRICE", "BUYINGPRICE");

            var encountered = new HashSet<int>();

            foreach (var row in ws.RowsUsed()
                .Where(r =>
                    r.RowNumber() > headerRow.RowNumber()))
            {
                if (row.Cell(sym).IsEmpty() &&
                    row.Cell(cc).IsEmpty())
                    continue;

                int serial = int.Parse(
                    row.Cell(sn).GetFormattedString(),
                    CultureInfo.InvariantCulture);

                var code = NormalizeCode(
                    row.Cell(cc).GetFormattedString());

                var symbol = NormalizeSymbol(
                    row.Cell(sym).GetFormattedString());

                if (!encountered.Add(serial))
                {
                    throw new InvalidOperationException(
                        $"Duplicate serial {serial} in Excel.");
                }

                if (serial <= 0 ||
                    code.Length is < 1 or > 40 ||
                    symbol.Length is < 1 or > 30)
                {
                    throw new InvalidOperationException(
                        $"Invalid serial/client/symbol on row {row.RowNumber()}.");
                }

                var cell = row.Cell(day);

                DateOnly date;

                if (cell.TryGetValue<DateTime>(out var dt))
                {
                    date = DateOnly.FromDateTime(dt);
                }
                else if (
                    !DateOnly.TryParse(
                        cell.GetFormattedString(),
                        CultureInfo.GetCultureInfo("en-IN"),
                        DateTimeStyles.None,
                        out date)
                    &&
                    !DateOnly.TryParse(
                        cell.GetFormattedString(),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out date))
                {
                    throw new InvalidOperationException(
                        $"Invalid buying date on row {row.RowNumber()}.");
                }

                decimal quantity = decimal.Parse(
                    row.Cell(qty).GetFormattedString(),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture);

                decimal buyPrice = decimal.Parse(
                    row.Cell(price).GetFormattedString(),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture);

                if (quantity <= 0 || buyPrice <= 0)
                {
                    throw new InvalidOperationException(
                        $"Invalid quantity/price on row {row.RowNumber()}.");
                }

                records.Add((
                    row.RowNumber(),
                    serial,
                    code,
                    symbol,
                    date,
                    quantity,
                    buyPrice
                ));
            }

            if (records.Count == 0)
                return BadRequest(new
                {
                    message = "Excel contains no purchases."
                });
        }
        catch (Exception ex)
            when (ex is FormatException
                or InvalidOperationException
                or OverflowException)
        {
            return BadRequest(new
            {
                message = ex.Message
            });
        }

        await using var tx =
            await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, ct);

        var clients = await db.PortfolioClients
            .Where(c => c.UserId == OwnerId)
            .ToDictionaryAsync(c => c.ClientCode, ct);

        var existing = await db.ClientStockPurchases
            .Where(p => p.UserId == OwnerId)
            .ToDictionaryAsync(p => p.SerialNo, ct);

        var errors = new List<string>();
        var newRows = new List<ClientStockPurchase>();

        int unchanged = 0;

        foreach (var row in records)
        {
            if (!clients.TryGetValue(
                row.Code,
                out var client))
            {
                errors.Add(
                    $"Row {row.Row}: Client code '{row.Code}' is not registered.");

                continue;
            }

            if (existing.TryGetValue(
                row.Serial,
                out var previous))
            {
                if (previous.ImportedFromExcel &&
                    previous.PortfolioClientId == client.Id &&
                    previous.Symbol == row.Symbol &&
                    previous.BuyingDate == row.Date &&
                    previous.Quantity == row.Qty &&
                    previous.BuyPrice == row.Price)
                {
                    unchanged++;
                }
                else
                {
                    errors.Add(
                        $"Row {row.Row}: Serial {row.Serial} already exists with different data.");
                }

                continue;
            }

            var lastSale = await db.ClientStockSales
                .Where(s =>
                    s.PortfolioClientId == client.Id &&
                    s.Symbol == row.Symbol)
                .MaxAsync(
                    s => (DateOnly?)s.SellingDate,
                    ct);

            if (lastSale.HasValue &&
                row.Date <= lastSale.Value)
            {
                errors.Add(
                    $"Row {row.Row}: Backdated purchase would alter existing FIFO for {row.Code}/{row.Symbol}.");

                continue;
            }

            newRows.Add(new ClientStockPurchase
            {
                UserId = OwnerId,
                PortfolioClientId = client.Id,
                Symbol = row.Symbol,
                SerialNo = row.Serial,
                ImportedFromExcel = true,
                BuyingDate = row.Date,
                Quantity = row.Qty,
                BuyPrice = row.Price
            });
        }

        if (errors.Count > 0)
        {
            return BadRequest(new
            {
                message = "Import cancelled; no rows saved.",
                errors
            });
        }

        db.ClientStockPurchases.AddRange(newRows);

        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Conflict(new
            {
                message =
                    "Import conflict (possibly duplicate serial). No rows saved."
            });
        }

        return Ok(new
        {
            message = "Excel imported",
            imported = newRows.Count,
            unchanged,
            total = records.Count
        });
    }

    // =====================================================
    // FIND CLIENT BY CODE
    // =====================================================

    private Task<PortfolioClient?> Client(
        string code,
        CancellationToken ct) =>
        db.PortfolioClients.SingleOrDefaultAsync(
            c => c.UserId == OwnerId &&
                 c.ClientCode == NormalizeCode(code),
            ct);
}
