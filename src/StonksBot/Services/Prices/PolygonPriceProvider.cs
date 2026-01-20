using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Serilog;
using StonksBot.Config;
using StonksBot.Util;
using TimeZoneConverter;

namespace StonksBot.Services.Prices;

public sealed class PolygonPriceProvider : IPriceProvider
{
    private readonly EnvConfig _config;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly SimpleRateLimiter _rateLimiter;

    private static readonly JsonSerializerOptions PrevCloseJsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public PolygonPriceProvider(EnvConfig config, IHttpClientFactory httpClientFactory, IMemoryCache cache)
    {
        _config = config;
        _httpClientFactory = httpClientFactory;
        _cache = cache;

        _rateLimiter = new SimpleRateLimiter(TimeSpan.FromSeconds(1));
    }

    public async Task<List<SymbolSearchResult>> SearchSymbolAsync(string query, CancellationToken ct = default)
    {
        var normalized = query.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            return new List<SymbolSearchResult>();

        var cacheKey = $"polygon:symbolsearch:{normalized.ToLowerInvariant()}";
        if (_cache.TryGetValue(cacheKey, out List<SymbolSearchResult>? cached) && cached != null)
            return cached;

        await _rateLimiter.WaitAsync(ct);

        var apiKey = _config.PolygonApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("POLYGON_API_KEY is required for Polygon provider");

        var client = _httpClientFactory.CreateClient();
        var url = $"https://api.polygon.io/v3/reference/tickers?search={Uri.EscapeDataString(normalized)}&market=stocks&active=true&limit=10";

        PolygonTickersResponse? response = null;
        try
        {
            using var req = CreateRequest(HttpMethod.Get, url, apiKey);
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                await LogPolygonFailureAsync(res, "reference tickers", normalized, ct);
                response = null;
            }
            else
            {
                response = await res.Content.ReadFromJsonAsync<PolygonTickersResponse>(cancellationToken: ct);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to search symbols for query {Query}", normalized);
        }

        var results = response?.results ?? new List<PolygonTickerItem>();

        var mapped = results
            .Where(r => !string.IsNullOrWhiteSpace(r.ticker) && !string.IsNullOrWhiteSpace(r.name))
            .Select(r => new SymbolSearchResult(r.ticker!.Trim().ToUpperInvariant(), r.name!.Trim(), r.primary_exchange?.Trim()))
            .DistinctBy(r => r.Ticker)
            .Take(10)
            .ToList();

        _cache.Set(cacheKey, mapped, TimeSpan.FromMinutes(10));
        return mapped;
    }

    public async Task<Quote?> GetQuoteAsync(string ticker, CancellationToken ct = default)
    {
        var t = ticker.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(t))
            return null;

        var cacheKey = $"polygon:quote:{t}";
        if (_cache.TryGetValue(cacheKey, out Quote? cached) && cached != null)
            return cached;

        await _rateLimiter.WaitAsync(ct);

        var apiKey = _config.PolygonApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("POLYGON_API_KEY is required for Polygon provider");

        var client = _httpClientFactory.CreateClient();
        var url = $"https://api.polygon.io/v2/last/trade/{Uri.EscapeDataString(t)}";

        PolygonLastTradeResponse? response = null;
        try
        {
            using var req = CreateRequest(HttpMethod.Get, url, apiKey);
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                await LogPolygonFailureAsync(res, "last trade", t, ct);
                response = null;
            }
            else
            {
                response = await res.Content.ReadFromJsonAsync<PolygonLastTradeResponse>(cancellationToken: ct);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to fetch last trade for {Ticker}", t);
        }

        var price = response?.results?.p;
        if (price == null || price <= 0)
        {
            var prev = await TryGetPrevCloseQuoteAsync(client, t, apiKey, ct);
            if (prev != null)
            {
                _cache.Set(cacheKey, prev, TimeSpan.FromSeconds(60));
                return prev;
            }

            return null;
        }

        var asOf = DateTimeOffset.UtcNow;
        if (response?.results?.t != null)
            asOf = ParsePolygonTimestamp(response.results.t.Value);

        var quote = new Quote(t, (decimal)price.Value, asOf);
        _cache.Set(cacheKey, quote, TimeSpan.FromSeconds(60));
        return quote;
    }

    private async Task<Quote?> TryGetPrevCloseQuoteAsync(HttpClient client, string ticker, string apiKey, CancellationToken ct)
    {
        var url = $"https://api.polygon.io/v2/aggs/ticker/{Uri.EscapeDataString(ticker)}/prev?adjusted=true";

        PolygonPrevCloseResponse? response = null;
        try
        {
            using var req = CreateRequest(HttpMethod.Get, url, apiKey);
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                await LogPolygonFailureAsync(res, "prev close", ticker, ct);
                response = null;
            }
            else
            {
                var json = await res.Content.ReadAsStringAsync(ct);
                try
                {
                    response = JsonSerializer.Deserialize<PolygonPrevCloseResponse>(json, PrevCloseJsonOptions);
                }
                catch (Exception ex)
                {
                    var snippet = json;
                    if (!string.IsNullOrWhiteSpace(snippet) && snippet.Length > 400)
                        snippet = snippet.Substring(0, 400);
                    Log.Warning(ex, "Failed to parse Polygon prev close response for {Ticker}. Body: {Body}", ticker, snippet);
                    response = null;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to fetch prev close for {Ticker}", ticker);
        }

        if (response == null || !string.Equals(response.status, "OK", StringComparison.OrdinalIgnoreCase))
            return null;

        var first = response.results?.FirstOrDefault();
        var close = first?.Close;
        if (close == null || close <= 0)
            return null;

        var asOf = DateTimeOffset.UtcNow;
        if (first?.TimestampMs != null)
            asOf = ParsePolygonTimestamp(first.TimestampMs.Value);

        return new Quote(ticker, (decimal)close.Value, asOf);
    }

    public async Task<Quote?> GetHistoricalDailyCloseAsync(string ticker, DateTimeOffset targetUtc, CancellationToken ct = default)
    {
        var t = ticker.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(t))
            return null;

        var cacheKey = $"polygon:dailyclose:{t}:{targetUtc:yyyyMMdd}";
        if (_cache.TryGetValue(cacheKey, out Quote? cached) && cached != null)
            return cached;

        await _rateLimiter.WaitAsync(ct);

        var apiKey = _config.PolygonApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("POLYGON_API_KEY is required for Polygon provider");

        var nyTz = TZConvert.GetTimeZoneInfo("America/New_York");
        var nyDate = TimeZoneInfo.ConvertTime(targetUtc, nyTz).Date;

        var client = _httpClientFactory.CreateClient();

        Quote? found = null;
        for (var offset = 0; offset >= -10; offset--)
        {
            var result = await TryGetOpenCloseCloseAsync(client, t, nyDate.AddDays(offset), apiKey, ct);
            if (result.Forbidden)
                return null;
            if (result.Quote != null)
            {
                found = result.Quote;
                break;
            }
        }

        if (found == null)
        {
            for (var offset = 1; offset <= 5; offset++)
            {
                var result = await TryGetOpenCloseCloseAsync(client, t, nyDate.AddDays(offset), apiKey, ct);
                if (result.Forbidden)
                    return null;
                if (result.Quote != null)
                {
                    found = result.Quote;
                    break;
                }
            }
        }

        if (found != null)
            _cache.Set(cacheKey, found, TimeSpan.FromHours(12));

        return found;
    }

    private async Task<(Quote? Quote, bool Forbidden)> TryGetOpenCloseCloseAsync(HttpClient client, string ticker, DateTime date, string apiKey, CancellationToken ct)
    {
        var dateStr = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var url = $"https://api.polygon.io/v1/open-close/{Uri.EscapeDataString(ticker)}/{dateStr}?adjusted=true";

        try
        {
            using var req = CreateRequest(HttpMethod.Get, url, apiKey);
            using var res = await client.SendAsync(req, ct);

            if (!res.IsSuccessStatusCode)
            {
                if (res.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    await LogPolygonFailureAsync(res, "open-close", $"{ticker} {dateStr}", ct);
                    return (null, true);
                }

                return (null, false);
            }

            var body = await res.Content.ReadAsStringAsync(ct);
            var parsed = JsonSerializer.Deserialize<PolygonOpenCloseResponse>(body, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                NumberHandling = JsonNumberHandling.AllowReadingFromString,
            });

            if (parsed == null || !string.Equals(parsed.status, "OK", StringComparison.OrdinalIgnoreCase))
                return (null, false);

            if (parsed.close == null || parsed.close <= 0)
                return (null, false);

            var asOf = new DateTimeOffset(date, TimeSpan.Zero);
            return (new Quote(ticker, (decimal)parsed.close.Value, asOf), false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to fetch open-close for {Ticker} on {Date}", ticker, dateStr);
            return (null, false);
        }
    }

    private static DateTimeOffset ParsePolygonTimestamp(long ts)
    {
        try
        {
            if (ts > 3_000_000_000_000_000)
                return DateTimeOffset.FromUnixTimeSeconds(ts / 1_000_000_000);

            if (ts > 3_000_000_000_000)
                return DateTimeOffset.FromUnixTimeMilliseconds(ts);

            return DateTimeOffset.FromUnixTimeSeconds(ts);
        }
        catch
        {
            return DateTimeOffset.UtcNow;
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string apiKey)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        return req;
    }

    private static async Task LogPolygonFailureAsync(HttpResponseMessage res, string operation, string detail, CancellationToken ct)
    {
        string? body = null;
        try
        {
            body = await res.Content.ReadAsStringAsync(ct);
            if (!string.IsNullOrWhiteSpace(body) && body.Length > 400)
                body = body.Substring(0, 400);
        }
        catch
        {
        }

        Log.Warning("Polygon {Operation} failed ({StatusCode}) for {Detail}. Body: {Body}", operation, (int)res.StatusCode, detail, body);
    }

    private sealed class PolygonTickersResponse
    {
        public List<PolygonTickerItem>? results { get; set; }
    }

    private sealed class PolygonTickerItem
    {
        public string? ticker { get; set; }
        public string? name { get; set; }
        public string? primary_exchange { get; set; }
    }

    private sealed class PolygonLastTradeResponse
    {
        public string? status { get; set; }
        public PolygonLastTradeResult? results { get; set; }
    }

    private sealed class PolygonLastTradeResult
    {
        public double? p { get; set; }
        public long? t { get; set; }
    }

    private sealed class PolygonAggsResponse
    {
        public string? status { get; set; }
        public List<PolygonAggResult>? results { get; set; }
    }

    private sealed class PolygonPrevCloseResponse
    {
        public string? status { get; set; }
        public List<PolygonPrevCloseResult>? results { get; set; }
    }

    private sealed class PolygonPrevCloseResult
    {
        [JsonPropertyName("t")]
        public long? TimestampMs { get; set; }

        [JsonPropertyName("c")]
        public double? Close { get; set; }
    }

    private sealed class PolygonAggResult
    {
        public long? t { get; set; }
        public double? c { get; set; }
    }

    private sealed class PolygonOpenCloseResponse
    {
        public string? status { get; set; }
        public string? symbol { get; set; }
        public string? from { get; set; }
        public double? close { get; set; }
    }
}
