
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StockPortfolio.Api.Data;
using StockPortfolio.Api.Helpers;
using StockPortfolio.Api.Services;

namespace StockPortfolio.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/client-portfolio")]
public sealed class ClientPortfolioController(
    AppDbContext db,
    HoldingsPriceService prices) : ControllerBase
{
    [HttpGet("{portfolioClientId:int}")]
    public async Task<IActionResult> GetByPortfolioClientId(
        [FromRoute] int portfolioClientId,
        [FromQuery] DateOnly? date,
        CancellationToken ct)
    {
        if (portfolioClientId <= 0)
        {
            return BadRequest(new
            {
                message = "Valid PortfolioClientId is required."
            });
        }

        var userId = User.GetUserId();

        var client = await db.PortfolioClients
            .AsNoTracking()
            .Where(x =>
                x.UserId == userId &&
                x.Id == portfolioClientId)
            .Select(x => new
            {
                x.Id,
                x.ClientCode,
                x.Name
            })
            .SingleOrDefaultAsync(ct);

        if (client is null)
        {
            return NotFound(new
            {
                message = "Client not found for the authenticated user."
            });
        }

        try
        {
            var result = await prices.GetAsync(
                userId,
                date,
                syncClosing: false,
                holdingId: null,
                ct: ct,
                portfolioClientId: portfolioClientId);

            return Ok(new
            {
                portfolioClientId = client.Id,
                clientCode = client.ClientCode,
                clientName = client.Name,
                result.Today,
                result.SelectedDate,
                result.Mode,
                result.Message,
                result.Failed,
                result.Errors,
                result.Items
            });
        }
        catch (MarketDataException ex)
        {
            return BadRequest(new
            {
                code = ex.Code,
                message = ex.Message
            });
        }
    }
}
