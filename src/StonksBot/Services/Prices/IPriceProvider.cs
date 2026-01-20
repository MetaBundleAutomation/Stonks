namespace StonksBot.Services.Prices;

public sealed record SymbolSearchResult(string Ticker, string Name, string? Exchange);

public sealed record Quote(string Ticker, decimal Price, DateTimeOffset AsOf);

public interface IPriceProvider
{
    Task<List<SymbolSearchResult>> SearchSymbolAsync(string query, CancellationToken ct = default);
    Task<Quote?> GetQuoteAsync(string ticker, CancellationToken ct = default);
    Task<Quote?> GetHistoricalDailyCloseAsync(string ticker, DateTimeOffset targetUtc, CancellationToken ct = default);
}
