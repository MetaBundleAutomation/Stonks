namespace StonksBot.Services.Prices;

public sealed class AlphaVantagePriceProvider : IPriceProvider
{
    public Task<List<SymbolSearchResult>> SearchSymbolAsync(string query, CancellationToken ct = default)
    {
        throw new NotImplementedException("Alpha Vantage provider not implemented in MVP");
    }

    public Task<Quote?> GetQuoteAsync(string ticker, CancellationToken ct = default)
    {
        throw new NotImplementedException("Alpha Vantage provider not implemented in MVP");
    }

    public Task<Quote?> GetHistoricalDailyCloseAsync(string ticker, DateTimeOffset targetUtc, CancellationToken ct = default)
    {
        throw new NotImplementedException("Alpha Vantage provider not implemented in MVP");
    }
}
