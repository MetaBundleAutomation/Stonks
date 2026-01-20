using System.Globalization;
using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;
using Serilog;
using StonksBot.Config;
using StonksBot.Util;

namespace StonksBot.Services.Prices;

public sealed class FinnhubPriceProvider : IPriceProvider
{
    private readonly EnvConfig _config;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly SimpleRateLimiter _rateLimiter;

    public FinnhubPriceProvider(EnvConfig config, IHttpClientFactory httpClientFactory, IMemoryCache cache)
    {
        _config = config;
        _httpClientFactory = httpClientFactory;
        _cache = cache;

        _rateLimiter = new SimpleRateLimiter(TimeSpan.FromSeconds(1));
    }

    public async Task<List<SymbolSearchResult>> SearchSymbolAsync(string query, CancellationToken ct = default)
    {
        var cacheKey = $"finnhub:symbolsearch:{query.ToLowerInvariant()}";
        if (_cache.TryGetValue(cacheKey, out List<SymbolSearchResult>? cached) && cached != null)
            return cached;

        await _rateLimiter.WaitAsync(ct);

        var apiKey = _config.FinnhubApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("FINNHUB_API_KEY is required for Finnhub provider");

        var client = _httpClientFactory.CreateClient();
        var url = $"https://finnhub.io/api/v1/search?q={Uri.EscapeDataString(query)}&token={Uri.EscapeDataString(apiKey)}";

        var response = await client.GetFromJsonAsync<FinnhubSearchResponse>(url, ct);
        var results = response?.result ?? new List<FinnhubSearchItem>();

        var mapped = results
            .Where(r => !string.IsNullOrWhiteSpace(r.symbol) && !string.IsNullOrWhiteSpace(r.description))
            .Select(r => new SymbolSearchResult(r.symbol!.Trim().ToUpperInvariant(), r.description!.Trim(), null))
            .DistinctBy(r => r.Ticker)
            .Take(10)
            .ToList();

        _cache.Set(cacheKey, mapped, TimeSpan.FromMinutes(10));
        return mapped;
    }

    public async Task<Quote?> GetQuoteAsync(string ticker, CancellationToken ct = default)
    {
        var t = ticker.Trim().ToUpperInvariant();
        var cacheKey = $"finnhub:quote:{t}";
        if (_cache.TryGetValue(cacheKey, out Quote? cached) && cached != null)
            return cached;

        await _rateLimiter.WaitAsync(ct);

        var apiKey = _config.FinnhubApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("FINNHUB_API_KEY is required for Finnhub provider");

        var client = _httpClientFactory.CreateClient();
        var url = $"https://finnhub.io/api/v1/quote?symbol={Uri.EscapeDataString(t)}&token={Uri.EscapeDataString(apiKey)}";

        FinnhubQuoteResponse? response = null;
        try
        {
            response = await client.GetFromJsonAsync<FinnhubQuoteResponse>(url, ct);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to fetch quote for {Ticker}", t);
        }

        if (response == null)
            return null;

        var price = (decimal)response.c;
        if (price <= 0)
            return null;

        var quote = new Quote(t, price, DateTimeOffset.UtcNow);
        _cache.Set(cacheKey, quote, TimeSpan.FromSeconds(60));
        return quote;
    }

    public async Task<Quote?> GetHistoricalDailyCloseAsync(string ticker, DateTimeOffset targetUtc, CancellationToken ct = default)
    {
        var t = ticker.Trim().ToUpperInvariant();
        var cacheKey = $"finnhub:dailyclose:{t}:{targetUtc:yyyyMMdd}";
        if (_cache.TryGetValue(cacheKey, out Quote? cached) && cached != null)
            return cached;

        await _rateLimiter.WaitAsync(ct);

        var apiKey = _config.FinnhubApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("FINNHUB_API_KEY is required for Finnhub provider");

        var targetUnix = targetUtc.ToUnixTimeSeconds();
        var fromUnix = targetUtc.AddDays(-45).ToUnixTimeSeconds();
        var toUnix = targetUtc.AddDays(5).ToUnixTimeSeconds();

        var client = _httpClientFactory.CreateClient();
        var url = $"https://finnhub.io/api/v1/stock/candle?symbol={Uri.EscapeDataString(t)}&resolution=D&from={fromUnix}&to={toUnix}&token={Uri.EscapeDataString(apiKey)}";

        FinnhubCandleResponse? response = null;
        try
        {
            response = await client.GetFromJsonAsync<FinnhubCandleResponse>(url, ct);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to fetch candles for {Ticker}", t);
        }

        if (response == null || !string.Equals(response.s, "ok", StringComparison.OrdinalIgnoreCase))
            return null;

        if (response.t == null || response.c == null || response.t.Length == 0 || response.c.Length == 0)
            return null;

        var count = Math.Min(response.t.Length, response.c.Length);
        var candles = new List<(long ts, double close)>(count);
        for (var i = 0; i < count; i++)
            candles.Add((response.t[i], response.c[i]));

        (long ts, double close)? chosen = candles
            .Where(x => x.ts <= targetUnix)
            .OrderByDescending(x => x.ts)
            .Cast<(long ts, double close)?>()
            .FirstOrDefault();

        if (chosen == null)
        {
            chosen = candles
                .Where(x => x.ts >= targetUnix)
                .OrderBy(x => x.ts)
                .Cast<(long ts, double close)?>()
                .FirstOrDefault();
        }

        if (chosen == null)
            return null;

        var price = (decimal)chosen.Value.close;
        if (price <= 0)
            return null;

        var asOf = DateTimeOffset.FromUnixTimeSeconds(chosen.Value.ts);
        var quote = new Quote(t, price, asOf);
        _cache.Set(cacheKey, quote, TimeSpan.FromHours(12));
        return quote;
    }

    private sealed class FinnhubSearchResponse
    {
        public List<FinnhubSearchItem>? result { get; set; }
    }

    private sealed class FinnhubSearchItem
    {
        public string? description { get; set; }
        public string? displaySymbol { get; set; }
        public string? symbol { get; set; }
        public string? type { get; set; }
    }

    private sealed class FinnhubQuoteResponse
    {
        public double c { get; set; }
    }

    private sealed class FinnhubCandleResponse
    {
        public string? s { get; set; }
        public double[]? c { get; set; }
        public long[]? t { get; set; }
    }
}
