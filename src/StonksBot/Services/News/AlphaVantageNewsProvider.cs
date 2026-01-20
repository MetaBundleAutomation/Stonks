namespace StonksBot.Services.News;

public sealed class AlphaVantageNewsProvider : INewsProvider
{
    public Task<List<NewsItem>> GetLatestNewsAsync(string ticker, int maxItems, CancellationToken ct = default)
    {
        throw new NotImplementedException("Alpha Vantage news provider not implemented in MVP");
    }
}
