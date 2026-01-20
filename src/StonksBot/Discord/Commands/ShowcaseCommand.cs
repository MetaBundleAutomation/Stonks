using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Discord.WebSocket;
using Serilog;
using StonksBot.Config;
using StonksBot.Data.Repos;
using StonksBot.Services.Prices;
using StonksBot.Util;
using TimeZoneConverter;

namespace StonksBot.Discord.Commands;

public sealed class ShowcaseCommand
{
    private readonly EnvConfig _config;
    private readonly DiscordSocketClient _client;
    private readonly TrackedStocksRepo _trackedStocks;
    private readonly IPriceProvider _prices;
    private readonly IHttpClientFactory _httpClientFactory;

    private const int ComponentsV2Flag = 1 << 15;
    private const int Green = 0x2ecc71;
    private const int Red = 0xe74c3c;
    private const int TrendDisplayPoints = 20;
    private const string DefaultHeldTimeframe = "7d";
    private const string DailyTrendAction = "dailytrend";

    public ShowcaseCommand(EnvConfig config, DiscordSocketClient client, TrackedStocksRepo trackedStocks, IPriceProvider prices, IHttpClientFactory httpClientFactory)
    {
        _config = config;
        _client = client;
        _trackedStocks = trackedStocks;
        _prices = prices;
        _httpClientFactory = httpClientFactory;
    }

    public async Task<bool> TrySendPortfolioSummarySingleMessageAsync(ulong channelId, string summaryText, List<string> tickersInOrder, DateTimeOffset localNow, TimeZoneInfo tz, CancellationToken ct = default)
    {
        if (tickersInOrder.Count == 0)
            return false;

        try
        {
            var containerComponents = new List<object>
            {
                new { type = 10, content = summaryText },
            };

            foreach (var raw in tickersInOrder)
            {
                ct.ThrowIfCancellationRequested();

                var ticker = raw.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(ticker))
                    continue;

                var identity = await GetIdentityAsync(ticker, ticker);
                if (identity == null)
                    continue;

                var entry = await ResolveEntryBaselineAsync(ticker, identity.CompanyName, localNow, tz);
                if (entry == null || !entry.IsHeld || entry.EntryPrice <= 0)
                    continue;

                var current = await GetMostRecentDailyCloseAsync(ticker, localNow);
                if (current == null)
                    continue;

                var trendRes = await GetTrendForTimeframeAsync(ticker, localNow, DefaultHeldTimeframe);
                var trend = trendRes.Trend;
                var trendLabel = trendRes.Label;
                if (trend == null)
                    continue;

                var pctChange = (current.Value - entry.EntryPrice) / entry.EntryPrice * 100m;
                var indicator = pctChange >= 0m ? "📈" : "📉";
                var titleLine = $"**{identity.Ticker}** — {identity.CompanyName}";
                var perfLine = $"{indicator} **{Formatting.Percent(pctChange)}** · **{entry.DaysHeld}d** held";
                var priceLine = $"Entry **{Formatting.Price(entry.EntryPrice)}** → Current **{Formatting.Price(current.Value)}**";
                var trendLine = $"**{trendLabel}**\n{trend.Sparkline}";

                var logoUrl = identity.LogoUrl;
                if (string.IsNullOrWhiteSpace(logoUrl))
                    logoUrl = _client.CurrentUser.GetAvatarUrl() ?? _client.CurrentUser.GetDefaultAvatarUrl();

                containerComponents.Add(new
                {
                    type = 9,
                    components = new object[]
                    {
                        new { type = 10, content = titleLine },
                        new { type = 10, content = perfLine },
                        new { type = 10, content = priceLine },
                    },
                    accessory = new
                    {
                        type = 11,
                        media = new { url = logoUrl },
                        description = $"{identity.Ticker} logo",
                    }
                });

                containerComponents.Add(new { type = 10, content = trendLine });
            }

            var payload = new Dictionary<string, object>
            {
                ["flags"] = ComponentsV2Flag,
                ["allowed_mentions"] = new { parse = Array.Empty<string>() },
                ["components"] = new object[]
                {
                    new
                    {
                        type = 17,
                        components = containerComponents.ToArray(),
                    }
                }
            };

            await SendComponentsV2MessageAsync(channelId, payload);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to send single-message portfolio summary");
            return false;
        }
    }

    public async Task<bool> TrySendPortfolioShowcaseBatchAsync(ulong channelId, string summaryText, List<string> tickersInOrder, DateTimeOffset localNow, TimeZoneInfo tz, CancellationToken ct = default)
    {
        if (tickersInOrder.Count == 0)
            return false;

        try
        {
            var allComponents = new List<object>
            {
                new
                {
                    type = 17,
                    components = new object[]
                    {
                        new { type = 10, content = summaryText }
                    }
                }
            };

            foreach (var raw in tickersInOrder)
            {
                var ticker = raw.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(ticker))
                    continue;

                var identity = await GetIdentityAsync(ticker, ticker);
                if (identity == null)
                    continue;

                var entry = await ResolveEntryBaselineAsync(ticker, identity.CompanyName, localNow, tz);
                if (entry == null || !entry.IsHeld || entry.EntryPrice <= 0)
                    continue;

                var current = await GetMostRecentDailyCloseAsync(ticker, localNow);
                if (current == null)
                    continue;

                var trendRes = await GetTrendForTimeframeAsync(ticker, localNow, DefaultHeldTimeframe);
                var trend = trendRes.Trend;
                var trendLabel = trendRes.Label;
                if (trend == null)
                    continue;

                var pctChange = (current.Value - entry.EntryPrice) / entry.EntryPrice * 100m;
                var indicator = pctChange >= 0m ? "📈" : "📉";
                var perfLine = $"{indicator} **{Formatting.Percent(pctChange)}** · **{entry.DaysHeld}d** held";
                var priceLine = $"Entry **{Formatting.Price(entry.EntryPrice)}** → Current **{Formatting.Price(current.Value)}**";

                var mainUp = current.Value >= entry.EntryPrice;
                int? accentColor = mainUp ? Green : Red;
                var trendAccentColor = trend.Up ? Green : Red;

                var header = $"# {identity.Ticker} — {identity.CompanyName}";
                var trendLine = $"**{trendLabel}**\n{trend.Sparkline}";

                var logoUrl = identity.LogoUrl;
                if (string.IsNullOrWhiteSpace(logoUrl))
                    logoUrl = _client.CurrentUser.GetAvatarUrl() ?? _client.CurrentUser.GetDefaultAvatarUrl();

                var containers = BuildShowcaseContainers(
                    accentColor: accentColor,
                    trendAccentColor: trendAccentColor,
                    header: header,
                    perfLines: new List<string> { perfLine },
                    priceLine: priceLine,
                    trendLine: trendLine,
                    thumbnailUrl: logoUrl,
                    ticker: identity.Ticker,
                    isHeld: true,
                    includeButtons: true,
                    heldButtonsAction: DailyTrendAction);

                allComponents.AddRange(containers);
            }

            var payload = new Dictionary<string, object>
            {
                ["flags"] = ComponentsV2Flag,
                ["allowed_mentions"] = new { parse = Array.Empty<string>() },
                ["components"] = allComponents.ToArray(),
            };

            await SendComponentsV2MessageAsync(channelId, payload);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to send portfolio showcase batch");
            return false;
        }
    }

    public async Task HandleAsync(DiscordSocketClient client, SocketMessage message, List<string> args)
    {
        if (args.Count != 1)
        {
            await message.Channel.SendMessageAsync($"Usage: `{_config.Prefix}showcase <ticker>`");
            return;
        }

        var query = args[0].Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            await message.Channel.SendMessageAsync($"Usage: `{_config.Prefix}showcase <ticker>`");
            return;
        }

        SymbolSearchResult? resolved;
        try
        {
            resolved = await ResolveSymbolAsync(query);
        }
        catch (Exception ex)
        {
            await message.Channel.SendMessageAsync($"Symbol search failed: {ex.Message}");
            return;
        }

        if (resolved == null)
        {
            await message.Channel.SendMessageAsync($"No matches found for `{query}`.");
            return;
        }

        var ticker = resolved.Ticker.Trim().ToUpperInvariant();

        var tz = TZConvert.GetTimeZoneInfo(_config.Timezone);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);

        var identity = await GetIdentityAsync(ticker, resolved.Name);
        if (identity == null)
        {
            await message.Channel.SendMessageAsync($"Could not resolve identity for `{ticker}`.");
            return;
        }

        var entry = await ResolveEntryBaselineAsync(ticker, identity.CompanyName, localNow, tz);
        if (entry == null)
        {
            await message.Channel.SendMessageAsync($"Could not resolve entry baseline for `{ticker}`.");
            return;
        }

        var current = await GetMostRecentDailyCloseAsync(ticker, localNow);
        if (current == null)
        {
            await message.Channel.SendMessageAsync($"Could not fetch a current daily close for `{ticker}`.");
            return;
        }

        if (entry.EntryPrice <= 0)
        {
            await message.Channel.SendMessageAsync($"Invalid entry price for `{ticker}`.");
            return;
        }

        var pctChange = (current.Value - entry.EntryPrice) / entry.EntryPrice * 100m;

        TrendInfo? trend;
        string trendLabel;
        List<string> perfLines;
        string? priceLine;

        if (entry.IsHeld)
        {
            var trendRes = await GetTrendForTimeframeAsync(ticker, localNow, DefaultHeldTimeframe);
            trend = trendRes.Trend;
            trendLabel = trendRes.Label;

            if (trend == null)
            {
                await message.Channel.SendMessageAsync($"Could not build trend line for `{ticker}`.");
                return;
            }

            var up = pctChange >= 0m;
            var indicator = up ? "📈" : "📉";
            var heldText = $"**{entry.DaysHeld}d** held";
            perfLines = new List<string> { $"{indicator} **{Formatting.Percent(pctChange)}** · {heldText}" };
            priceLine = $"Entry **{Formatting.Price(entry.EntryPrice)}** → Current **{Formatting.Price(current.Value)}**";
        }
        else
        {
            trend = await Get30DayTrendAsync(ticker, localNow);
            trendLabel = "30 Day Trend";
            if (trend == null)
            {
                await message.Channel.SendMessageAsync($"Could not build trend line for `{ticker}`.");
                return;
            }

            var breakdown = await GetNotHeldPerformanceBreakdownAsync(ticker, localNow);
            if (breakdown == null)
            {
                await message.Channel.SendMessageAsync($"Could not build performance breakdown for `{ticker}`.");
                return;
            }

            perfLines = breakdown;
            priceLine = null;
        }

        var mainUp = current.Value >= entry.EntryPrice;
        int? accentColor = entry.IsHeld ? (mainUp ? Green : Red) : null;
        var trendAccentColor = trend.Up ? Green : Red;

        var header = $"# {identity.Ticker} — {identity.CompanyName}";
        var trendLine = $"**{trendLabel}**\n{trend.Sparkline}";

        var logoUrl = identity.LogoUrl;
        if (string.IsNullOrWhiteSpace(logoUrl))
            logoUrl = _client.CurrentUser.GetAvatarUrl() ?? _client.CurrentUser.GetDefaultAvatarUrl();

        var payload = BuildComponentsV2Payload(
            accentColor: accentColor,
            trendAccentColor: trendAccentColor,
            header: header,
            perfLines: perfLines,
            priceLine: priceLine,
            trendLine: trendLine,
            thumbnailUrl: logoUrl,
            ticker: identity.Ticker,
            isHeld: entry.IsHeld);

        try
        {
            await SendComponentsV2MessageAsync(message.Channel.Id, payload);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to send showcase message");
            await message.Channel.SendMessageAsync("Failed to post showcase card.");
        }
    }

    public async Task<bool> TrySendPortfolioShowcaseAsync(ulong channelId, string ticker, DateTimeOffset localNow, TimeZoneInfo tz, CancellationToken ct = default)
    {
        ticker = ticker.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(ticker))
            return false;

        try
        {
            var identity = await GetIdentityAsync(ticker, ticker);
            if (identity == null)
                return false;

            var entry = await ResolveEntryBaselineAsync(ticker, identity.CompanyName, localNow, tz);
            if (entry == null || !entry.IsHeld)
                return false;

            var current = await GetMostRecentDailyCloseAsync(ticker, localNow);
            if (current == null || entry.EntryPrice <= 0)
                return false;

            var trendRes = await GetTrendForTimeframeAsync(ticker, localNow, DefaultHeldTimeframe);
            var trend = trendRes.Trend;
            var trendLabel = trendRes.Label;
            if (trend == null)
                return false;

            var pctChange = (current.Value - entry.EntryPrice) / entry.EntryPrice * 100m;
            var up = pctChange >= 0m;
            var indicator = up ? "📈" : "📉";

            var perfLine = $"{indicator} **{Formatting.Percent(pctChange)}** · **{entry.DaysHeld}d** held";
            var priceLine = $"Entry **{Formatting.Price(entry.EntryPrice)}** → Current **{Formatting.Price(current.Value)}**";

            var mainUp = current.Value >= entry.EntryPrice;
            int? accentColor = mainUp ? Green : Red;
            var trendAccentColor = trend.Up ? Green : Red;

            var header = $"# {identity.Ticker} — {identity.CompanyName}";
            var trendLine = $"**{trendLabel}**\n{trend.Sparkline}";

            var logoUrl = identity.LogoUrl;
            if (string.IsNullOrWhiteSpace(logoUrl))
                logoUrl = _client.CurrentUser.GetAvatarUrl() ?? _client.CurrentUser.GetDefaultAvatarUrl();

            var payload = BuildComponentsV2Payload(
                accentColor: accentColor,
                trendAccentColor: trendAccentColor,
                header: header,
                perfLines: new List<string> { perfLine },
                priceLine: priceLine,
                trendLine: trendLine,
                thumbnailUrl: logoUrl,
                ticker: identity.Ticker,
                isHeld: true);

            await SendComponentsV2MessageAsync(channelId, payload);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to send portfolio showcase for {Ticker}", ticker);
            return false;
        }
        finally
        {
            if (ct.CanBeCanceled)
                ct.ThrowIfCancellationRequested();
        }
    }

    private async Task<SymbolSearchResult?> ResolveSymbolAsync(string query)
    {
        var results = await _prices.SearchSymbolAsync(query);
        if (results.Count == 0)
            return null;

        var exact = results.FirstOrDefault(r => string.Equals(r.Ticker, query, StringComparison.OrdinalIgnoreCase));
        return exact ?? results[0];
    }

    private sealed record Identity(string Ticker, string CompanyName, string? LogoUrl);

    private async Task<Identity?> GetIdentityAsync(string ticker, string fallbackName)
    {
        string? name = string.IsNullOrWhiteSpace(fallbackName) ? null : fallbackName;
        string? logo = null;

        if (!string.IsNullOrWhiteSpace(_config.PolygonApiKey))
        {
            var client = _httpClientFactory.CreateClient();
            var url = $"https://api.polygon.io/v3/reference/tickers/{Uri.EscapeDataString(ticker)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.PolygonApiKey);

            try
            {
                using var res = await client.SendAsync(req);
                if (res.IsSuccessStatusCode)
                {
                    var json = await res.Content.ReadAsStringAsync();
                    var parsed = JsonSerializer.Deserialize<PolygonTickerDetailsResponse>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (!string.IsNullOrWhiteSpace(parsed?.results?.name))
                        name = parsed.results.name.Trim();

                    var maybeLogo = parsed?.results?.branding?.logo_url;
                    if (!string.IsNullOrWhiteSpace(maybeLogo))
                        logo = maybeLogo.Trim();
                }
            }
            catch
            {
            }
        }

        if (string.IsNullOrWhiteSpace(name))
            return null;

        return new Identity(ticker, name!, logo);
    }

    private sealed record EntryBaseline(decimal EntryPrice, DateTimeOffset EntryDate, int DaysHeld, bool IsHeld);

    private async Task<EntryBaseline?> ResolveEntryBaselineAsync(string ticker, string companyName, DateTimeOffset localNow, TimeZoneInfo tz)
    {
        var tracked = await _trackedStocks.GetByTickerAsync(ticker);
        if (tracked != null && tracked.Active)
        {
            var startAt = DateTimeOffset.Parse(tracked.StartAt);
            var startLocal = TimeZoneInfo.ConvertTime(startAt, tz);
            var daysHeld = Math.Max(0, (int)(localNow.Date - startLocal.Date).TotalDays);

            var startPrice = await GetDailyCloseAtOrBeforeAsync(ticker, startLocal.Date);
            return new EntryBaseline(startPrice ?? tracked.AddedPrice, startAt, daysHeld, true);
        }

        var entryLocalDate = localNow.Date.AddDays(-30);
        var entryPrice = await GetDailyCloseAtOrBeforeAsync(ticker, entryLocalDate);
        if (entryPrice == null)
            return null;

        var utcMidnight = new DateTimeOffset(new DateTime(entryLocalDate.Year, entryLocalDate.Month, entryLocalDate.Day, 0, 0, 0, DateTimeKind.Utc));
        var daysHeldShowcase = Math.Max(0, (int)(localNow.Date - entryLocalDate).TotalDays);
        return new EntryBaseline(entryPrice.Value, utcMidnight, daysHeldShowcase, false);
    }

    private async Task<decimal?> GetMostRecentDailyCloseAsync(string ticker, DateTimeOffset localNow)
    {
        var nyTz = TZConvert.GetTimeZoneInfo("America/New_York");
        var nyDate = TimeZoneInfo.ConvertTime(localNow, nyTz).Date;

        var agg = await GetAggBoundaryBarAsync(ticker, nyDate.AddDays(-14), nyDate, sort: "desc");
        if (agg != null)
            return agg.Close;

        for (var i = 0; i <= 10; i++)
        {
            var d = nyDate.AddDays(-i);
            var close = await GetDailyCloseForTradingDateAsync(ticker, d);
            if (close != null)
                return close.Value;
        }

        return null;
    }

    private async Task<decimal?> GetDailyCloseAtOrBeforeAsync(string ticker, DateTime localDate)
    {
        var nyTz = TZConvert.GetTimeZoneInfo("America/New_York");
        var nyDate = TimeZoneInfo.ConvertTime(new DateTimeOffset(localDate, TimeSpan.Zero), nyTz).Date;

        for (var i = 0; i <= 14; i++)
        {
            var d = nyDate.AddDays(-i);
            var close = await GetDailyCloseForTradingDateAsync(ticker, d);
            if (close != null)
                return close.Value;
        }

        return null;
    }

    private async Task<decimal?> GetDailyCloseForTradingDateAsync(string ticker, DateTime date)
    {
        if (string.IsNullOrWhiteSpace(_config.PolygonApiKey))
            return null;

        var client = _httpClientFactory.CreateClient();
        var dateStr = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var url = $"https://api.polygon.io/v1/open-close/{Uri.EscapeDataString(ticker)}/{dateStr}?adjusted=true";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.PolygonApiKey);

        using var res = await client.SendAsync(req);
        if (res.StatusCode == HttpStatusCode.NotFound)
            return null;

        if (!res.IsSuccessStatusCode)
            return null;

        var json = await res.Content.ReadAsStringAsync();
        var parsed = JsonSerializer.Deserialize<PolygonOpenCloseResponse>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString });
        if (parsed == null || !string.Equals(parsed.status, "OK", StringComparison.OrdinalIgnoreCase))
            return null;

        if (parsed.close == null || parsed.close <= 0)
            return null;

        return (decimal)parsed.close.Value;
    }

    private async Task<List<AggBar>?> GetDailyAggBarsAsync(string ticker, DateTime fromNyDate, DateTime toNyDate)
    {
        if (string.IsNullOrWhiteSpace(_config.PolygonApiKey))
            return null;

        var fromStr = fromNyDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var toStr = toNyDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var client = _httpClientFactory.CreateClient();
        var url = $"https://api.polygon.io/v2/aggs/ticker/{Uri.EscapeDataString(ticker)}/range/1/day/{fromStr}/{toStr}?adjusted=true&sort=asc&limit=50000";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.PolygonApiKey);

        using var res = await client.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            return null;

        var json = await res.Content.ReadAsStringAsync();
        var parsed = JsonSerializer.Deserialize<PolygonAggsResponse>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString });
        if (parsed?.results == null || parsed.results.Count < 2)
            return null;

        var bars = parsed.results
            .Where(r => r != null && r.c.HasValue && r.h.HasValue && r.l.HasValue)
            .Select(r => new AggBar((decimal)r!.c!.Value, (decimal)r!.h!.Value, (decimal)r!.l!.Value))
            .ToList();

        return bars.Count < 2 ? null : bars;
    }

    private async Task<AggBar?> GetAggBoundaryBarAsync(string ticker, DateTime fromNyDate, DateTime toNyDate, string sort)
    {
        if (string.IsNullOrWhiteSpace(_config.PolygonApiKey))
            return null;

        var fromStr = fromNyDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var toStr = toNyDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var client = _httpClientFactory.CreateClient();
        var url = $"https://api.polygon.io/v2/aggs/ticker/{Uri.EscapeDataString(ticker)}/range/1/day/{fromStr}/{toStr}?adjusted=true&sort={sort}&limit=1";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.PolygonApiKey);

        using var res = await client.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            return null;

        var json = await res.Content.ReadAsStringAsync();
        var parsed = JsonSerializer.Deserialize<PolygonAggsResponse>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString });
        var bar = parsed?.results?.FirstOrDefault(r => r != null && r.c.HasValue && r.h.HasValue && r.l.HasValue);
        if (bar == null)
            return null;

        return new AggBar((decimal)bar.c!.Value, (decimal)bar.h!.Value, (decimal)bar.l!.Value);
    }

    private static TrendInfo? BuildTrendFromBars(List<AggBar> bars, int points)
    {
        var closes = bars.Select(b => b.Close).ToList();
        if (closes.Count > points)
            closes = closes.Skip(closes.Count - points).ToList();

        if (closes.Count < 2)
            return null;

        var min = closes.Min();
        var max = closes.Max();

        const string blocks = "▁▂▃▄▅▆▇█";

        if (max - min <= 0)
            return new TrendInfo(new string(blocks[4], closes.Count), closes[0], closes[^1]);

        var sb = new StringBuilder(closes.Count);
        foreach (var v in closes)
        {
            var t = (double)((v - min) / (max - min));
            var idx = (int)Math.Round(t * 7, MidpointRounding.AwayFromZero);
            idx = Math.Clamp(idx, 0, 7);
            sb.Append(blocks[idx]);
        }

        return new TrendInfo(sb.ToString(), closes[0], closes[^1]);
    }

    private async Task<List<string>?> GetNotHeldPerformanceBreakdownAsync(string ticker, DateTimeOffset localNow)
    {
        if (string.IsNullOrWhiteSpace(_config.PolygonApiKey))
            return null;

        var nyTz = TZConvert.GetTimeZoneInfo("America/New_York");
        var nyDate = TimeZoneInfo.ConvertTime(localNow, nyTz).Date;

        async Task<string> BuildLineAsync(string label, int daysBack)
        {
            var from = nyDate.AddDays(-daysBack);
            var to = nyDate;

            var startTask = GetAggBoundaryBarAsync(ticker, from, to, sort: "asc");
            var endTask = GetAggBoundaryBarAsync(ticker, from, to, sort: "desc");
            await Task.WhenAll(startTask, endTask);

            var start = await startTask;
            var end = await endTask;
            if (start == null || end == null)
                return $"**{label}**: N/A";

            if (start.Close <= 0)
                return $"{label}: N/A";

            var pct = (end.Close - start.Close) / start.Close * 100m;
            return $"{label}: ${Formatting.Price(start.Close)} -> ${Formatting.Price(end.Close)} ({Formatting.Percent(pct)})";
        }

        var oneDay = BuildLineAsync("1 Day", daysBack: 1);
        var sevenDay = BuildLineAsync("7 Day", daysBack: 7);
        var oneMonth = BuildLineAsync("1 Month", daysBack: 30);
        var oneYear = BuildLineAsync("1 Year", daysBack: 365);

        await Task.WhenAll(oneDay, sevenDay, oneMonth, oneYear);

        return new List<string>
        {
            await oneDay,
            await sevenDay,
            await oneMonth,
            await oneYear,
        };
    }

    public async Task HandleComponentAsync(SocketMessageComponent component)
    {
        if (component.Data?.CustomId == null)
            return;

        var customId = component.Data.CustomId;
        if (!customId.StartsWith("showcase:", StringComparison.OrdinalIgnoreCase))
            return;

        var parts = customId.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 4)
            return;

        var action = parts[1].ToLowerInvariant();
        if (!string.Equals(action, "trend", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(action, DailyTrendAction, StringComparison.OrdinalIgnoreCase))
            return;

        var timeframe = parts[2].ToLowerInvariant();
        var ticker = parts[3].Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(ticker))
            return;

        if (string.Equals(action, DailyTrendAction, StringComparison.OrdinalIgnoreCase))
            await DeferInteractionChannelMessageAsync(component);
        else
            await DeferInteractionUpdateAsync(component);

        try
        {
            var tz = TZConvert.GetTimeZoneInfo(_config.Timezone);
            var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);

            var identity = await GetIdentityAsync(ticker, ticker);
            if (identity == null)
                return;

            var entry = await ResolveEntryBaselineAsync(ticker, identity.CompanyName, localNow, tz);
            if (entry == null || !entry.IsHeld)
                return;

            var current = await GetMostRecentDailyCloseAsync(ticker, localNow);
            if (current == null || entry.EntryPrice <= 0)
                return;

            var pctChange = (current.Value - entry.EntryPrice) / entry.EntryPrice * 100m;
            var up = pctChange >= 0m;
            var indicator = up ? "📈" : "📉";

            var (trend, trendLabel) = await GetTrendForTimeframeAsync(ticker, localNow, timeframe);
            if (trend == null)
                return;

            var mainUp = current.Value >= entry.EntryPrice;
            int? accentColor = mainUp ? Green : Red;
            var trendAccentColor = trend.Up ? Green : Red;

            var header = $"# {identity.Ticker} — {identity.CompanyName}";
            var heldText = $"**{entry.DaysHeld}d** held";
            var perfLines = new List<string> { $"{indicator} **{Formatting.Percent(pctChange)}** · {heldText}" };
            var priceLine = $"Entry **{Formatting.Price(entry.EntryPrice)}** → Current **{Formatting.Price(current.Value)}**";
            var trendLine = $"**{trendLabel}**\n{trend.Sparkline}";

            var logoUrl = identity.LogoUrl;
            if (string.IsNullOrWhiteSpace(logoUrl))
                logoUrl = _client.CurrentUser.GetAvatarUrl() ?? _client.CurrentUser.GetDefaultAvatarUrl();

            var payload = BuildComponentsV2Payload(
                accentColor: accentColor,
                trendAccentColor: trendAccentColor,
                header: header,
                perfLines: perfLines,
                priceLine: priceLine,
                trendLine: trendLine,
                thumbnailUrl: logoUrl,
                ticker: identity.Ticker,
                isHeld: true);

            await EditOriginalInteractionResponseAsync(component, payload);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Showcase trend button failed");
        }
    }

    private async Task DeferInteractionChannelMessageAsync(SocketMessageComponent component)
    {
        var client = _httpClientFactory.CreateClient();
        var url = $"https://discord.com/api/v10/interactions/{component.Id}/{component.Token}/callback";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bot", _config.DiscordToken);
        req.Content = new StringContent("{\"type\":5}", Encoding.UTF8, "application/json");
        try
        {
            using var _ = await client.SendAsync(req);
        }
        catch
        {
        }
    }

    private async Task<(TrendInfo? Trend, string Label)> GetTrendForTimeframeAsync(string ticker, DateTimeOffset localNow, string timeframe)
    {
        var (daysBack, label) = timeframe switch
        {
            "1d" => (1, "1 Day Trend"),
            "7d" => (7, "7 Day Trend"),
            "1m" => (30, "1 Month Trend"),
            "1y" => (365, "1 Year Trend"),
            _ => (30, "30 Day Trend"),
        };

        var nyTz = TZConvert.GetTimeZoneInfo("America/New_York");
        var nyDate = TimeZoneInfo.ConvertTime(localNow, nyTz).Date;
        var from = nyDate.AddDays(-(daysBack + 5));

        (int Multiplier, string Timespan)? intraday = timeframe switch
        {
            "1d" => (5, "minute"),
            "7d" => (30, "minute"),
            _ => null,
        };

        List<AggBar>? bars = null;
        if (intraday.HasValue)
        {
            bars = await GetAggBarsAsync(ticker, intraday.Value.Multiplier, intraday.Value.Timespan, from, nyDate);
        }

        bars ??= await GetDailyAggBarsAsync(ticker, from, nyDate);
        if (bars == null)
            return (null, label);

        var closes = bars.Select(b => b.Close).ToList();
        var trend = BuildTrendFromSeries(closes, TrendDisplayPoints);
        return (trend, label);
    }

    private async Task<List<AggBar>?> GetAggBarsAsync(string ticker, int multiplier, string timespan, DateTime fromNyDate, DateTime toNyDate)
    {
        if (string.IsNullOrWhiteSpace(_config.PolygonApiKey))
            return null;

        var fromStr = fromNyDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var toStr = toNyDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var client = _httpClientFactory.CreateClient();
        var url = $"https://api.polygon.io/v2/aggs/ticker/{Uri.EscapeDataString(ticker)}/range/{multiplier}/{timespan}/{fromStr}/{toStr}?adjusted=true&sort=asc&limit=50000";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.PolygonApiKey);

        using var res = await client.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            return null;

        var json = await res.Content.ReadAsStringAsync();
        var parsed = JsonSerializer.Deserialize<PolygonAggsResponse>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString });
        if (parsed?.results == null || parsed.results.Count < 2)
            return null;

        var bars = parsed.results
            .Where(r => r != null && r.c.HasValue && r.h.HasValue && r.l.HasValue)
            .Select(r => new AggBar((decimal)r!.c!.Value, (decimal)r!.h!.Value, (decimal)r!.l!.Value))
            .ToList();

        return bars.Count < 2 ? null : bars;
    }

    private static TrendInfo? BuildTrendFromSeries(List<decimal> values, int outputPoints)
    {
        if (values.Count < 2)
            return null;

        var sampled = ResampleSeries(values, outputPoints);
        if (sampled.Count < 2)
            return null;

        var min = sampled.Min();
        var max = sampled.Max();

        const string blocks = "▁▂▃▄▅▆▇█";

        if (max - min <= 0)
            return new TrendInfo(new string(blocks[4], sampled.Count), values[0], values[^1]);

        var sb = new StringBuilder(sampled.Count);
        foreach (var v in sampled)
        {
            var t = (double)((v - min) / (max - min));
            var idx = (int)Math.Round(t * 7, MidpointRounding.AwayFromZero);
            idx = Math.Clamp(idx, 0, 7);
            sb.Append(blocks[idx]);
        }

        return new TrendInfo(sb.ToString(), values[0], values[^1]);
    }

    private static List<decimal> ResampleSeries(IReadOnlyList<decimal> values, int outputPoints)
    {
        if (outputPoints <= 0)
            return new List<decimal>();

        if (values.Count == 0)
            return new List<decimal>();

        if (values.Count == 1)
            return Enumerable.Repeat(values[0], outputPoints).ToList();

        if (outputPoints == 1)
            return new List<decimal> { values[^1] };

        var result = new List<decimal>(outputPoints);
        for (var i = 0; i < outputPoints; i++)
        {
            var pos = (double)i * (values.Count - 1) / (outputPoints - 1);
            var lo = (int)Math.Floor(pos);
            var hi = (int)Math.Ceiling(pos);
            if (lo == hi)
            {
                result.Add(values[lo]);
                continue;
            }

            var t = (decimal)(pos - lo);
            var v = values[lo] + (values[hi] - values[lo]) * t;
            result.Add(v);
        }

        return result;
    }

    private async Task DeferInteractionUpdateAsync(SocketMessageComponent component)
    {
        var client = _httpClientFactory.CreateClient();
        var url = $"https://discord.com/api/v10/interactions/{component.Id}/{component.Token}/callback";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bot", _config.DiscordToken);
        req.Content = new StringContent("{\"type\":6}", Encoding.UTF8, "application/json");
        try
        {
            using var _ = await client.SendAsync(req);
        }
        catch
        {
        }
    }

    private async Task EditOriginalInteractionResponseAsync(SocketMessageComponent component, object payload)
    {
        var appId = _client.CurrentUser.Id;
        var url = $"https://discord.com/api/v10/webhooks/{appId}/{component.Token}/messages/@original";

        var client = _httpClientFactory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Patch, url);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var res = await client.SendAsync(req);
        if (!res.IsSuccessStatusCode)
        {
            var body = await res.Content.ReadAsStringAsync();
            if (!string.IsNullOrWhiteSpace(body) && body.Length > 400)
                body = body.Substring(0, 400);
            throw new InvalidOperationException($"Discord interaction edit failed: {(int)res.StatusCode} {res.StatusCode} {body}");
        }
    }

    private sealed record TrendInfo(string Sparkline, decimal StartPrice, decimal EndPrice)
    {
        public bool Up => EndPrice >= StartPrice;
    }

    private async Task<TrendInfo?> Get30DayTrendAsync(string ticker, DateTimeOffset localNow)
    {
        if (string.IsNullOrWhiteSpace(_config.PolygonApiKey))
            return null;

        var nyTz = TZConvert.GetTimeZoneInfo("America/New_York");
        var nyDate = TimeZoneInfo.ConvertTime(localNow, nyTz).Date;

        var from = nyDate.AddDays(-90);
        var to = nyDate;

        var bars = await GetDailyAggBarsAsync(ticker, from, to);
        if (bars == null)
            return null;

        return BuildTrendFromBars(bars, points: 30);
    }

    private static List<object> BuildShowcaseContainers(int? accentColor, int trendAccentColor, string header, List<string> perfLines, string? priceLine, string trendLine, string thumbnailUrl, string ticker, bool isHeld, bool includeButtons, string heldButtonsAction)
    {
        object[] buttons = includeButtons
            ? (isHeld
                ? new object[]
                {
                    new { type = 2, style = 2, label = "1 Day", custom_id = $"showcase:{heldButtonsAction}:1d:{ticker}" },
                    new { type = 2, style = 2, label = "7 Day", custom_id = $"showcase:{heldButtonsAction}:7d:{ticker}" },
                    new { type = 2, style = 2, label = "1 Month", custom_id = $"showcase:{heldButtonsAction}:1m:{ticker}" },
                    new { type = 2, style = 2, label = "1 Year", custom_id = $"showcase:{heldButtonsAction}:1y:{ticker}" },
                }
                : new object[]
                {
                    new { type = 2, style = 3, label = "Add To Porfolio", custom_id = $"showcase:add:{ticker}" },
                })
            : Array.Empty<object>();

        var cleanedPerfLines = perfLines
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        var extraBeforeSection = new List<string>();
        var sectionLines = new List<string>();
        var extraAfterSection = new List<string>();

        if (isHeld)
        {
            sectionLines.AddRange(cleanedPerfLines);
            if (!string.IsNullOrWhiteSpace(priceLine))
                sectionLines.Add(priceLine);
        }
        else
        {
            extraBeforeSection.AddRange(cleanedPerfLines.Take(1));
            sectionLines.AddRange(cleanedPerfLines.Skip(1).Take(3));
            extraAfterSection.AddRange(cleanedPerfLines.Skip(4));
        }

        if (sectionLines.Count == 0)
            sectionLines.Add("N/A");

        if (sectionLines.Count > 3)
            sectionLines = sectionLines.Take(3).ToList();

        var sectionComponents = sectionLines
            .Select(l => (object)new { type = 10, content = l })
            .ToArray();

        var containerComponents = new List<object>
        {
            new { type = 10, content = header },
        };

        foreach (var line in extraBeforeSection)
            containerComponents.Add(new { type = 10, content = line });

        containerComponents.Add(new
        {
            type = 9,
            components = sectionComponents,
            accessory = new
            {
                type = 11,
                media = new { url = thumbnailUrl },
                description = $"{ticker} logo",
            }
        });

        foreach (var line in extraAfterSection)
            containerComponents.Add(new { type = 10, content = line });

        if (includeButtons)
        {
            containerComponents.Add(new
            {
                type = 1,
                components = buttons
            });
        }

        var mainContainer = new Dictionary<string, object>
        {
            ["type"] = 17,
            ["components"] = containerComponents.ToArray(),
        };

        if (accentColor.HasValue)
            mainContainer["accent_color"] = accentColor.Value;

        var trendContainer = new
        {
            type = 17,
            accent_color = trendAccentColor,
            components = new object[]
            {
                new { type = 10, content = trendLine },
            }
        };

        return new List<object> { mainContainer, trendContainer };
    }

    private static object BuildComponentsV2Payload(int? accentColor, int trendAccentColor, string header, List<string> perfLines, string? priceLine, string trendLine, string thumbnailUrl, string ticker, bool isHeld)
    {
        var components = BuildShowcaseContainers(
            accentColor: accentColor,
            trendAccentColor: trendAccentColor,
            header: header,
            perfLines: perfLines,
            priceLine: priceLine,
            trendLine: trendLine,
            thumbnailUrl: thumbnailUrl,
            ticker: ticker,
            isHeld: isHeld,
            includeButtons: true,
            heldButtonsAction: "trend");

        return new Dictionary<string, object>
        {
            ["flags"] = ComponentsV2Flag,
            ["allowed_mentions"] = new { parse = Array.Empty<string>() },
            ["components"] = components.ToArray(),
        };
    }

    private async Task SendComponentsV2MessageAsync(ulong channelId, object payload)
    {
        var client = _httpClientFactory.CreateClient();
        var url = $"https://discord.com/api/v10/channels/{channelId}/messages";

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bot", _config.DiscordToken);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var res = await client.SendAsync(req);
        if (!res.IsSuccessStatusCode)
        {
            var body = await res.Content.ReadAsStringAsync();
            if (!string.IsNullOrWhiteSpace(body) && body.Length > 400)
                body = body.Substring(0, 400);
            throw new InvalidOperationException($"Discord REST send failed: {(int)res.StatusCode} {res.StatusCode} {body}");
        }
    }

    private sealed class PolygonTickerDetailsResponse
    {
        public PolygonTickerDetailsResult? results { get; set; }
    }

    private sealed class PolygonTickerDetailsResult
    {
        public string? name { get; set; }
        public PolygonBranding? branding { get; set; }
    }

    private sealed class PolygonBranding
    {
        public string? logo_url { get; set; }
    }

    private sealed class PolygonOpenCloseResponse
    {
        public string? status { get; set; }
        public double? close { get; set; }
    }

    private sealed record AggBar(decimal Close, decimal High, decimal Low);

    private sealed class PolygonAggsResponse
    {
        public List<PolygonAggBar?>? results { get; set; }
    }

    private sealed class PolygonAggBar
    {
        public double? c { get; set; }
        public double? h { get; set; }
        public double? l { get; set; }
    }
}
