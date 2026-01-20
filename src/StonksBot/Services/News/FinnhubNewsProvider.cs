using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;
using StonksBot.Config;
using StonksBot.Util;

namespace StonksBot.Services.News;

public sealed class FinnhubNewsProvider : INewsProvider
{
    private readonly EnvConfig _config;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly SimpleRateLimiter _rateLimiter;

    public FinnhubNewsProvider(EnvConfig config, IHttpClientFactory httpClientFactory, IMemoryCache cache)
    {
        _config = config;
        _httpClientFactory = httpClientFactory;
        _cache = cache;

        _rateLimiter = new SimpleRateLimiter(TimeSpan.FromSeconds(1));
    }

    public async Task<List<NewsItem>> GetLatestNewsAsync(string ticker, int maxItems, CancellationToken ct = default)
    {
        var t = ticker.Trim().ToUpperInvariant();
        var cacheKey = $"finnhub:news:{t}";
        if (_cache.TryGetValue(cacheKey, out List<NewsItem>? cached) && cached != null)
            return cached.Take(maxItems).ToList();

        await _rateLimiter.WaitAsync(ct);

        var apiKey = _config.FinnhubApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("FINNHUB_API_KEY is required for Finnhub provider");

        var client = _httpClientFactory.CreateClient();

        var to = DateTimeOffset.UtcNow.Date;
        var from = to.AddDays(-7);

        var url = $"https://finnhub.io/api/v1/company-news?symbol={Uri.EscapeDataString(t)}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&token={Uri.EscapeDataString(apiKey)}";

        var response = await client.GetFromJsonAsync<List<FinnhubNewsItem>>(url, ct) ?? new List<FinnhubNewsItem>();

        var items = response
            .Where(r => !string.IsNullOrWhiteSpace(r.headline) && !string.IsNullOrWhiteSpace(r.url))
            .OrderByDescending(r => r.datetime)
            .Take(Math.Max(maxItems, 10))
            .Select(r => new NewsItem(
                Headline: r.headline!.Trim(),
                Url: r.url!.Trim(),
                PublishedAt: DateTimeOffset.FromUnixTimeSeconds(r.datetime),
                Source: r.source?.Trim() ?? ""
            ))
            .ToList();

        _cache.Set(cacheKey, items, TimeSpan.FromMinutes(30));
        return items.Take(maxItems).ToList();
    }

    private sealed class FinnhubNewsItem
    {
        public long datetime { get; set; }
        public string? headline { get; set; }
        public string? source { get; set; }
        public string? url { get; set; }
    }
}
