
using System.Globalization;
using ClosedXML.Excel;
using StockPortfolio.Api.Models;

namespace StockPortfolio.Api.Services;

// =========================================================
// EXCEL PURCHASE ROW
// =========================================================

public sealed record ExcelPurchaseRow(
    int SerialNo,
    string ClientCode,
    string CompanyName,
    string Symbol,
    string Exchange,
    DateOnly BuyingDate,
    decimal BuyingQuantity,
    decimal BuyingPrice,
    string? InstrumentKey
);

// =========================================================
// INTERFACE
// =========================================================

public interface IExcelImportService
{
    IReadOnlyList<ExcelPurchaseRow> Read(Stream stream);
}

// =========================================================
// EXCEL IMPORT SERVICE
// =========================================================

public sealed class ExcelImportService : IExcelImportService
{
    // =====================================================
    // COLUMN ALIASES
    // =====================================================

    private static readonly string[] SerialAliases =
    [
        "serial no",
        "serial number",
        "serial",
        "sr no",
        "sr no.",
        "sr. no",
        "s no",
        "s.no",
        "id",
        "unique id"
    ];

    private static readonly string[] ClientCodeAliases =
    [
        "client code",
        "clientcode",
        "client id",
        "clientid",
        "customer code",
        "customer id"
    ];

    private static readonly string[] SymbolAliases =
    [
        "symbol",
        "stock symbol",
        "scrip",
        "ticker",
        "stock",
        "stock name"
    ];

    private static readonly string[] ExchangeAliases =
    [
        "exchange",
        "stock exchange"
    ];

    private static readonly string[] DateAliases =
    [
        "date",
        "buy date",
        "buying date",
        "purchase date"
    ];

    private static readonly string[] PriceAliases =
    [
        "buy price",
        "buying price",
        "purchase price",
        "rate"
    ];

    private static readonly string[] QuantityAliases =
    [
        "quantity",
        "buy quantity",
        "buying quantity",
        "purchase quantity",
        "qty",
        "quet"
    ];

    // =====================================================
    // SUPPORTED INDIAN DATE FORMATS
    // =====================================================

    private static readonly string[] IndianDateFormats =
    [
        "dd/MM/yyyy",
        "d/M/yyyy",
        "dd/MM/yy",
        "d/M/yy",

        "dd-MM-yyyy",
        "d-M-yyyy",
        "dd-MM-yy",
        "d-M-yy",

        "dd.MM.yyyy",
        "d.M.yyyy",

        "yyyy-MM-dd",
        "yyyy/MM/dd",

        "dd MMM yyyy",
        "d MMM yyyy",
        "dd MMMM yyyy",
        "d MMMM yyyy"
    ];

    // =====================================================
    // READ EXCEL
    // =====================================================

    public IReadOnlyList<ExcelPurchaseRow> Read(Stream stream)
    {
        try
        {
            using var workbook = new XLWorkbook(stream);

            var sheet = workbook.Worksheets.FirstOrDefault()
                ?? throw new InvalidOperationException(
                    "The Excel file does not contain a worksheet.");

            var used = sheet.RangeUsed()
                ?? throw new InvalidOperationException(
                    "The Excel worksheet is empty.");

            // =============================================
            // FIND HEADER ROW
            // =============================================

            var headerRowNumber = FindHeaderRow(used);

            if (headerRowNumber == 0)
            {
                throw new InvalidOperationException(
                    "The header row was not found. " +
                    "Required columns are SERIAL NO, CLIENT CODE, " +
                    "SYMBOL, EXCHANGE, BUYING DATE, " +
                    "QUANTITY and BUY PRICE.");
            }

            // =============================================
            // READ HEADERS
            // =============================================

            var headers = sheet
                .Row(headerRowNumber)
                .CellsUsed()
                .Select(cell => new
                {
                    Name = Normalize(cell.GetString()),
                    Column = cell.Address.ColumnNumber
                })
                .Where(x => x.Name.Length > 0)
                .GroupBy(
                    x => x.Name,
                    StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    x => x.Key,
                    x => x.Select(y => y.Column).ToList(),
                    StringComparer.OrdinalIgnoreCase);

            // =============================================
            // FIND REQUIRED COLUMNS
            // =============================================

            var serialColumn = FindColumn(
                headers, SerialAliases);

            var clientCodeColumn = FindColumn(
                headers, ClientCodeAliases);

            var symbolColumn = FindColumn(
                headers, SymbolAliases);

            var exchangeColumn = FindColumn(
                headers, ExchangeAliases);

            var dateColumn = FindColumn(
                headers, DateAliases);

            var priceColumn = FindColumn(
                headers, PriceAliases);

            var quantityColumn = FindColumn(
                headers, QuantityAliases);

            // =============================================
            // PREPARE ROW COLLECTION
            // =============================================

            var rows = new List<ExcelPurchaseRow>();
            var errors = new List<string>();

            var serials = new HashSet<int>();

            // =============================================
            // PROCESS EXCEL ROWS
            // =============================================

            for (
                var rowNumber = headerRowNumber + 1;
                rowNumber <= used.LastRow().RowNumber();
                rowNumber++)
            {
                var row = sheet.Row(rowNumber);

                // =========================================
                // SYMBOL
                // =========================================

                var symbolText = row
                    .Cell(symbolColumn)
                    .GetFormattedString()
                    .Trim();

                // Ignore completely empty rows
                if (string.IsNullOrWhiteSpace(symbolText))
                {
                    continue;
                }

                // =========================================
                // SERIAL NO
                // =========================================

                if (!TryReadInt(
                        row.Cell(serialColumn),
                        out var serialNo) ||
                    serialNo <= 0)
                {
                    errors.Add(
                        $"Row {rowNumber}: Serial No must be " +
                        "a positive whole number.");

                    continue;
                }

                if (!serials.Add(serialNo))
                {
                    errors.Add(
                        $"Row {rowNumber}: Serial No {serialNo} " +
                        "is duplicated in the Excel file.");

                    continue;
                }

                // =========================================
                // CLIENT CODE (MANDATORY)
                // =========================================

                var clientCode = row
                    .Cell(clientCodeColumn)
                    .GetFormattedString()
                    .Trim()
                    .ToUpperInvariant();

                if (string.IsNullOrWhiteSpace(clientCode))
                {
                    errors.Add(
                        $"Row {rowNumber}: Client Code is required " +
                        $"for Serial No {serialNo}.");

                    continue;
                }

                if (clientCode.Length > 40)
                {
                    errors.Add(
                        $"Row {rowNumber}: Client Code cannot " +
                        "exceed 40 characters.");

                    continue;
                }

                // =========================================
                // EXCHANGE
                // =========================================
                // Exchange is retained for market-price
                // lookup. Client-wise grouping is handled
                // separately by HoldingsController.
                // =========================================

                var exchange = row
                    .Cell(exchangeColumn)
                    .GetFormattedString()
                    .Trim()
                    .ToUpperInvariant();

                if (string.IsNullOrWhiteSpace(exchange))
                {
                    exchange = "NSE";
                }

                // =========================================
                // BUYING DATE - DD/MM/YYYY
                // =========================================

                var dateCell = row.Cell(dateColumn);

                if (!TryReadDate(
                        dateCell,
                        out var buyingDate))
                {
                    errors.Add(
                        $"Row {rowNumber}: Buying date for " +
                        $"symbol '{symbolText}' is missing or invalid. " +
                        "Expected DD/MM/YYYY format.");

                    continue;
                }

                // =========================================
                // BUY PRICE
                // =========================================

                if (!TryReadDecimal(
                        row.Cell(priceColumn),
                        out var buyingPrice) ||
                    buyingPrice <= 0)
                {
                    errors.Add(
                        $"Row {rowNumber}: Buy price for " +
                        $"symbol '{symbolText}' must be " +
                        "greater than zero.");

                    continue;
                }

                // =========================================
                // QUANTITY
                // =========================================

                if (!TryReadDecimal(
                        row.Cell(quantityColumn),
                        out var buyingQuantity) ||
                    buyingQuantity <= 0)
                {
                    errors.Add(
                        $"Row {rowNumber}: Quantity for " +
                        $"symbol '{symbolText}' must be " +
                        "greater than zero.");

                    continue;
                }

                // =========================================
                // NORMALIZE SYMBOL
                // =========================================

                string symbol;

                try
                {
                    symbol = TradingSymbols.Normalize(
                        symbolText,
                        exchange);
                }
                catch (MarketDataException ex)
                {
                    errors.Add(
                        $"Row {rowNumber}: {ex.Message}");

                    continue;
                }

                // =========================================
                // COMPANY NAME
                // =========================================

                var companyName = symbol;

                // =========================================
                // ADD PURCHASE ROW
                // =========================================

                rows.Add(
                    new ExcelPurchaseRow(
                        SerialNo: serialNo,
                        ClientCode: clientCode,
                        CompanyName: companyName,
                        Symbol: symbol,
                        Exchange: exchange,
                        BuyingDate: buyingDate,
                        BuyingQuantity: buyingQuantity,
                        BuyingPrice: buyingPrice,
                        InstrumentKey: null
                    ));
            }

            // =============================================
            // VALIDATION ERRORS
            // =============================================

            if (errors.Count > 0)
            {
                throw new InvalidOperationException(
                    "Excel validation failed. " +
                    string.Join(" ", errors.Take(10)));
            }

            // =============================================
            // NO VALID RECORDS
            // =============================================

            if (rows.Count == 0)
            {
                throw new InvalidOperationException(
                    "No valid stock purchase records " +
                    "were found in the Excel file.");
            }

            return rows;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"The Excel file could not be read: {ex.Message}",
                ex);
        }
    }

    // =====================================================
    // FIND HEADER ROW
    // =====================================================

    private static int FindHeaderRow(IXLRange used)
    {
        foreach (var row in used.RowsUsed().Take(20))
        {
            var values = row
                .CellsUsed()
                .Select(x => Normalize(x.GetString()))
                .ToList();

            if (
                HasAlias(values, SerialAliases) &&
                HasAlias(values, ClientCodeAliases) &&
                HasAlias(values, SymbolAliases) &&
                HasAlias(values, ExchangeAliases) &&
                HasAlias(values, DateAliases) &&
                HasAlias(values, PriceAliases) &&
                HasAlias(values, QuantityAliases))
            {
                return row.RowNumber();
            }
        }

        return 0;
    }

    // =====================================================
    // CHECK HEADER ALIAS
    // =====================================================

    private static bool HasAlias(
        IEnumerable<string> values,
        IEnumerable<string> aliases)
    {
        var expected = aliases
            .Select(Normalize)
            .ToHashSet(
                StringComparer.OrdinalIgnoreCase);

        return values.Any(expected.Contains);
    }

    // =====================================================
    // FIND COLUMN
    // =====================================================

    private static int FindColumn(
        IReadOnlyDictionary<string, List<int>> headers,
        IEnumerable<string> aliases,
        bool required = true)
    {
        foreach (var alias in aliases)
        {
            var normalizedAlias = Normalize(alias);

            if (
                headers.TryGetValue(
                    normalizedAlias,
                    out var columns) &&
                columns.Count > 0)
            {
                return columns[0];
            }
        }

        if (required)
        {
            throw new InvalidOperationException(
                $"Required Excel column is missing: " +
                $"{aliases.First()}.");
        }

        return 0;
    }

    // =====================================================
    // READ INTEGER
    // =====================================================

    private static bool TryReadInt(
        IXLCell cell,
        out int value)
    {
        if (cell.TryGetValue<int>(out value))
        {
            return true;
        }

        var text = cell
            .GetFormattedString()
            .Trim();

        return int.TryParse(
            text,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out value);
    }

    // =====================================================
    // READ DECIMAL
    // =====================================================

    private static bool TryReadDecimal(
        IXLCell cell,
        out decimal value)
    {
        if (cell.TryGetValue<decimal>(out value))
        {
            return true;
        }

        var text = cell
            .GetFormattedString()
            .Replace(",", "")
            .Replace("₹", "")
            .Trim();

        return decimal.TryParse(
            text,
            NumberStyles.Any,
            CultureInfo.InvariantCulture,
            out value);
    }

    // =====================================================
    // READ DATE - INDIAN DD/MM/YYYY
    // =====================================================
    //
    // Important:
    //
    // 12/08/2026 = 12 August 2026
    // 08/12/2026 = 08 December 2026
    //
    // Native dates use their stored value. Text dates use Indian date formats.
    //
    // =====================================================

    private static bool TryReadDate(
        IXLCell cell,
        out DateOnly value)
    {
        value = default;

        if (cell.DataType == XLDataType.DateTime && cell.TryGetValue<DateTime>(out var nativeDate))
        {
            value = DateOnly.FromDateTime(nativeDate);
            return true;
        }

        // =============================================
        // 1. READ DISPLAYED EXCEL DATE
        // =============================================

        var text = cell
            .GetFormattedString()
            .Trim();

        // =============================================
        // 2. PARSE DD/MM/YYYY FIRST
        // =============================================

        if (!string.IsNullOrWhiteSpace(text))
        {
            if (DateTime.TryParseExact(
                    text,
                    IndianDateFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var parsedDate))
            {
                value = DateOnly.FromDateTime(
                    parsedDate);

                return true;
            }

            // A text date must follow a supported
            // format. Do not silently reinterpret it
            // using another locale.
            if (cell.DataType == XLDataType.Text)
            {
                return false;
            }
        }

        // =============================================
        // 3. FALLBACK - NATIVE EXCEL DATE
        // =============================================

        if (cell.TryGetValue<DateTime>(
                out var excelDate))
        {
            value = DateOnly.FromDateTime(
                excelDate);

            return true;
        }

        // =============================================
        // 4. DATETIMEOFFSET FALLBACK
        // =============================================

        if (cell.TryGetValue<DateTimeOffset>(
                out var dateOffset))
        {
            value = DateOnly.FromDateTime(
                dateOffset.DateTime);

            return true;
        }

        return false;
    }

    // =====================================================
    // NORMALIZE HEADER / TEXT
    // =====================================================

    private static string Normalize(string value)
    {
        return new string(
            value
                .Trim()
                .ToLowerInvariant()
                .Where(char.IsLetterOrDigit)
                .ToArray());
    }
}
