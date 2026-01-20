namespace StonksBot.Services.News;

public sealed record NewsItem(string Headline, string Url, DateTimeOffset PublishedAt, string Source);

public interface INewsProvider
{
    Task<List<NewsItem>> GetLatestNewsAsync(string ticker, int maxItems, CancellationToken ct = default);
}
