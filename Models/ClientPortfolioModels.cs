using System.ComponentModel.DataAnnotations;

namespace StockPortfolio.Api.Models;

// Client ownership is independent of login users. Each authenticated user manages their own clients.
public sealed class PortfolioClient
{
    public int Id { get; set; }
    public int UserId { get; set; }
    [MaxLength(40)] public string ClientCode { get; set; } = string.Empty;
    [MaxLength(150)]
    public string? Name { get; set; }

    [MaxLength(30)]
    public string? MobileNumber { get; set; }

    [MaxLength(180)]
    public string? Email { get; set; }

    [MaxLength(200)]
    public string? Location { get; set; }

    public DateOnly? ClientSince { get; set; }

    public DateTime? CreatedAtIst { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<ClientStockPurchase> Purchases { get; set; } = new List<ClientStockPurchase>();
    public ICollection<ClientStockSale> Sales { get; set; } = new List<ClientStockSale>();
}

public sealed class ClientStockPurchase
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int PortfolioClientId { get; set; }
    public PortfolioClient Client { get; set; } = null!;
    [MaxLength(30)] public string Symbol { get; set; } = string.Empty;
    public int SerialNo { get; set; }
    public bool ImportedFromExcel { get; set; }
    public DateOnly BuyingDate { get; set; }
    public decimal Quantity { get; set; }
    public decimal BuyPrice { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<ClientStockSaleAllocation> Allocations { get; set; } = new List<ClientStockSaleAllocation>();
}

public sealed class ClientStockSale
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int PortfolioClientId { get; set; }
    public PortfolioClient Client { get; set; } = null!;
    [MaxLength(30)] public string Symbol { get; set; } = string.Empty;
    public DateOnly SellingDate { get; set; }
    public decimal Quantity { get; set; }
    public decimal SalePrice { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<ClientStockSaleAllocation> Allocations { get; set; } = new List<ClientStockSaleAllocation>();
}

public sealed class ClientStockSaleAllocation
{
    public int Id { get; set; }
    public int ClientStockSaleId { get; set; }
    public ClientStockSale Sale { get; set; } = null!;
    public int ClientStockPurchaseId { get; set; }
    public ClientStockPurchase Purchase { get; set; } = null!;
    public decimal Quantity { get; set; }
    public decimal BuyPrice { get; set; }
    public DateOnly BuyingDate { get; set; }
}
