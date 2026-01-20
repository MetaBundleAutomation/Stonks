using Discord.WebSocket;
using StonksBot.Config;
using StonksBot.Discord;
using StonksBot.Data.Repos;
using StonksBot.Scheduler;
using StonksBot.Services.Prices;
using StonksBot.Util;
using TimeZoneConverter;

namespace StonksBot.Discord.Commands;

public sealed class PredictionCommand
{
    private readonly EnvConfig _config;
    private readonly TrackedStocksRepo _trackedStocks;
    private readonly IPriceProvider _prices;
    private readonly PendingPickStore _picks;
    private readonly DailyPostService _daily;

    public PredictionCommand(EnvConfig config, TrackedStocksRepo trackedStocks, IPriceProvider prices, PendingPickStore picks, DailyPostService daily)
    {
        _config = config;
        _trackedStocks = trackedStocks;
        _prices = prices;
        _picks = picks;
        _daily = daily;
    }

    private async Task HandleStartAsync(SocketMessage message, List<string> args)
    {
        if (args.Count != 2)
        {
            await message.Channel.SendMessageAsync($"Usage: `{_config.Prefix}prediction start <ticker> <YYYY-MM-DD>`");
            return;
        }

        var ticker = args[0].Trim().ToUpperInvariant();
        var date = args[1].Trim();

        var existing = await _trackedStocks.GetByTickerAsync(ticker);
        if (existing == null || !existing.Active)
        {
            await message.Channel.SendMessageAsync($"`{ticker}` is not currently tracked.");
            return;
        }

        if (!TryParseLocalDateToUtcIso(date, out var startAtIso))
        {
            await message.Channel.SendMessageAsync("Start date must be `YYYY-MM-DD`.");
            return;
        }

        if (IsStartDateInFuture(startAtIso))
        {
            await message.Channel.SendMessageAsync("Start date cannot be in the future.");
            return;
        }

        Quote? currentQuote = null;
        try
        {
            currentQuote = await _prices.GetQuoteAsync(ticker);
        }
        catch
        {
        }

        if (currentQuote == null)
        {
            await message.Channel.SendMessageAsync($"Could not fetch current quote for `{ticker}`.");
            return;
        }

        var entry = await ResolveEntryPriceAsync(ticker, startAtIso, currentQuote);
        if (entry == null)
        {
            await message.Channel.SendMessageAsync($"Could not fetch entry price for `{ticker}` on the start date.");
            return;
        }

        await _trackedStocks.SetStartAtAsync(ticker, startAtIso);
        await _trackedStocks.SetAddedPriceAsync(ticker, entry.Value);
        await message.Channel.SendMessageAsync($"Updated **{ticker}** start date to {startAtIso} with entry **{Formatting.Price(entry.Value)}**.");
    }

    private bool IsStartDateInFuture(string startAtIso)
    {
        var tz = TZConvert.GetTimeZoneInfo(_config.Timezone);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var startAt = DateTimeOffset.Parse(startAtIso);
        var startLocal = TimeZoneInfo.ConvertTime(startAt, tz);
        return startLocal.Date > localNow.Date;
    }

    private async Task<decimal?> ResolveEntryPriceAsync(string ticker, string startAtIso, Quote currentQuote)
    {
        var tz = TZConvert.GetTimeZoneInfo(_config.Timezone);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var startAt = DateTimeOffset.Parse(startAtIso);
        var startLocal = TimeZoneInfo.ConvertTime(startAt, tz);

        if (startLocal.Date == localNow.Date)
            return currentQuote.Price;

        var localMidday = new DateTime(startLocal.Year, startLocal.Month, startLocal.Day, 12, 0, 0, DateTimeKind.Unspecified);
        var utcMidday = TimeZoneInfo.ConvertTimeToUtc(localMidday, tz);
        var targetUtc = new DateTimeOffset(utcMidday, TimeSpan.Zero);

        Quote? historical = null;
        try
        {
            historical = await _prices.GetHistoricalDailyCloseAsync(ticker, targetUtc);
        }
        catch
        {
        }

        return historical?.Price;
    }

    private bool TryParseLocalDateToUtcIso(string yyyyMmDd, out string startAtIso)
    {
        startAtIso = string.Empty;
        if (!DateTime.TryParseExact(yyyyMmDd, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
            return false;

        var tz = TZConvert.GetTimeZoneInfo(_config.Timezone);
        var localMidnight = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(localMidnight, tz);
        startAtIso = new DateTimeOffset(utc, TimeSpan.Zero).ToString("o");
        return true;
    }

    public async Task HandleAsync(DiscordSocketClient client, SocketMessage message, List<string> args)
    {
        var sub = args.Count > 0 ? args[0].ToLowerInvariant() : "help";

        switch (sub)
        {
            case "add":
                await HandleAddAsync(message, args.Skip(1).ToList());
                return;
            case "pick":
                await HandlePickAsync(message, args.Skip(1).ToList());
                return;
            case "start":
                await HandleStartAsync(message, args.Skip(1).ToList());
                return;
            case "remove":
            case "rm":
                await HandleRemoveAsync(message, args.Skip(1).ToList());
                return;
            case "list":
                await HandleListAsync(message);
                return;
            case "show":
                await HandleShowAsync(message, args.Skip(1).ToList());
                return;
            case "summary":
                await HandleSummaryAsync(message, args.Skip(1).ToList());
                return;
            case "help":
            default:
                await message.Channel.SendMessageAsync(GetHelp());
                return;
        }
    }

    private async Task HandleAddAsync(SocketMessage message, List<string> args)
    {
        if (args.Count == 0)
        {
            await message.Channel.SendMessageAsync($"Usage: `{_config.Prefix}prediction add <query> [--start YYYY-MM-DD]`");
            return;
        }

        string? startDate = null;
        var queryParts = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (string.Equals(a, "--start", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                startDate = args[i + 1];
                i++;
                continue;
            }

            queryParts.Add(a);
        }

        var query = string.Join(' ', queryParts).Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            await message.Channel.SendMessageAsync($"Usage: `{_config.Prefix}prediction add <query> [--start YYYY-MM-DD]`");
            return;
        }

        var startAtIso = DateTimeOffset.UtcNow.ToString("o");
        if (!string.IsNullOrWhiteSpace(startDate))
        {
            if (!TryParseLocalDateToUtcIso(startDate, out startAtIso))
            {
                await message.Channel.SendMessageAsync("Start date must be `YYYY-MM-DD`.");
                return;
            }
        }

        if (IsStartDateInFuture(startAtIso))
        {
            await message.Channel.SendMessageAsync("Start date cannot be in the future.");
            return;
        }

        List<SymbolSearchResult> results;
        try
        {
            results = await _prices.SearchSymbolAsync(query);
        }
        catch (Exception ex)
        {
            await message.Channel.SendMessageAsync($"Search failed: {ex.Message}");
            return;
        }

        if (results.Count == 0)
        {
            await message.Channel.SendMessageAsync($"No matches found for `{query}`.");
            return;
        }

        if (results.Count == 1)
        {
            await AddResolvedAsync(message, results[0], startAtIso);
            return;
        }

        var top = results.Take(5).ToList();
        _picks.Set(message.Author.Id, query, startAtIso, top);

        var lines = new List<string>();
        lines.Add($"Multiple matches for `{query}`. Pick one:");

        for (var i = 0; i < top.Count; i++)
        {
            var r = top[i];
            lines.Add($"`{i + 1}.` **{r.Ticker}** - {r.Name}");
        }

        lines.Add($"Reply with `{_config.Prefix}prediction pick <n>`.");
        await message.Channel.SendMessageAsync(string.Join("\n", lines));
    }

    private async Task HandlePickAsync(SocketMessage message, List<string> args)
    {
        if (args.Count != 1 || !int.TryParse(args[0], out var n))
        {
            await message.Channel.SendMessageAsync($"Usage: `{_config.Prefix}prediction pick <n>`");
            return;
        }

        if (!_picks.TryGet(message.Author.Id, out var pending))
        {
            await message.Channel.SendMessageAsync($"No pending picks. Use `{_config.Prefix}prediction add <query>` first.");
            return;
        }

        if (n < 1 || n > pending.Results.Count)
        {
            await message.Channel.SendMessageAsync($"Pick must be between 1 and {pending.Results.Count}.");
            return;
        }

        var selected = pending.Results[n - 1];
        _picks.Clear(message.Author.Id);
        await AddResolvedAsync(message, selected, pending.StartAtIso);
    }

    private async Task AddResolvedAsync(SocketMessage message, SymbolSearchResult symbol, string startAtIso)
    {
        var ticker = symbol.Ticker.Trim().ToUpperInvariant();

        Quote? currentQuote;
        try
        {
            currentQuote = await _prices.GetQuoteAsync(ticker);
        }
        catch (Exception ex)
        {
            await message.Channel.SendMessageAsync($"Quote fetch failed: {ex.Message}");
            return;
        }

        if (currentQuote == null)
        {
            await message.Channel.SendMessageAsync($"Could not fetch a quote for `{ticker}`.");
            return;
        }

        var entry = await ResolveEntryPriceAsync(ticker, startAtIso, currentQuote);
        if (entry == null)
        {
            await message.Channel.SendMessageAsync($"Could not fetch entry price for `{ticker}` on the start date.");
            return;
        }

        var nowIso = DateTimeOffset.UtcNow.ToString("o");
        var addedBy = message.Author.ToString();

        await _trackedStocks.UpsertAsync(
            ticker: ticker,
            name: symbol.Name,
            exchange: symbol.Exchange,
            addedAtIso: nowIso,
            startAtIso: startAtIso,
            addedPrice: entry.Value,
            addedBy: addedBy,
            note: null,
            active: true);

        await message.Channel.SendMessageAsync($"Tracking **{ticker}** at entry **{Formatting.Price(entry.Value)}**.");
    }

    private async Task HandleRemoveAsync(SocketMessage message, List<string> args)
    {
        if (args.Count != 1)
        {
            await message.Channel.SendMessageAsync($"Usage: `{_config.Prefix}prediction remove <ticker>`");
            return;
        }

        var ticker = args[0].Trim().ToUpperInvariant();
        var existing = await _trackedStocks.GetByTickerAsync(ticker);
        if (existing == null)
        {
            await message.Channel.SendMessageAsync($"`{ticker}` is not tracked.");
            return;
        }

        await _trackedStocks.SetActiveAsync(ticker, active: false);
        await message.Channel.SendMessageAsync($"Stopped tracking **{ticker}**.");
    }

    private async Task HandleListAsync(SocketMessage message)
    {
        var stocks = await _trackedStocks.GetActiveAsync();
        if (stocks.Count == 0)
        {
            await message.Channel.SendMessageAsync($"No tracked stocks. Use `{_config.Prefix}prediction add <query>`.");
            return;
        }

        var lines = new List<string>();
        lines.Add("Tracked stocks:");
        foreach (var s in stocks)
            lines.Add($"- **{s.Ticker}** ({s.Name})");

        await message.Channel.SendMessageAsync(string.Join("\n", lines));
    }

    private async Task HandleShowAsync(SocketMessage message, List<string> args)
    {
        if (args.Count != 1)
        {
            await message.Channel.SendMessageAsync($"Usage: `{_config.Prefix}prediction show <ticker>`");
            return;
        }

        var ticker = args[0].Trim().ToUpperInvariant();
        var stock = await _trackedStocks.GetByTickerAsync(ticker);
        if (stock == null || !stock.Active)
        {
            await message.Channel.SendMessageAsync($"`{ticker}` is not currently tracked.");
            return;
        }

        Quote? quote = null;
        try
        {
            quote = await _prices.GetQuoteAsync(ticker);
        }
        catch
        {
        }

        var pct = 0m;
        var currentPrice = quote?.Price;
        if (currentPrice.HasValue && stock.AddedPrice != 0)
            pct = (currentPrice.Value - stock.AddedPrice) / stock.AddedPrice * 100m;

        var tz = TZConvert.GetTimeZoneInfo(_config.Timezone);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var startAt = DateTimeOffset.Parse(stock.StartAt);
        var startLocal = TimeZoneInfo.ConvertTime(startAt, tz);
        var daysHeld = Math.Max(0, (int)(localNow.Date - startLocal.Date).TotalDays);

        var lines = new List<string>();
        lines.Add($"**{stock.Ticker}** - {stock.Name}");
        lines.Add($"Entry: **{Formatting.Price(stock.AddedPrice)}** ({stock.AddedAt})");
        lines.Add($"Start: {stock.StartAt}");
        if (quote != null)
            lines.Add($"Current: **{Formatting.Price(quote.Price)}** ({Formatting.Percent(pct)})");
        else
            lines.Add("Current: (n/a)");
        lines.Add($"Days held: **{daysHeld}**");

        await message.Channel.SendMessageAsync(string.Join("\n", lines));
    }

    private async Task HandleSummaryAsync(SocketMessage message, List<string> args)
    {
        var refresh = args.Any(a => string.Equals(a, "--refresh", StringComparison.OrdinalIgnoreCase));

        DailyPostResult? result;
        try
        {
            result = await _daily.EnsureDailyPostAsync(refresh: refresh);
        }
        catch (Exception ex)
        {
            await message.Channel.SendMessageAsync($"Daily summary failed: {ex.Message}");
            return;
        }

        if (result == null)
        {
            await message.Channel.SendMessageAsync("Daily summary could not be posted.");
            return;
        }

        if (refresh)
        {
            await message.Channel.SendMessageAsync($"Refreshed daily summary for **{result.Date}**. Thread: <#{result.ThreadId}>.");
        }
        else if (result.CreatedNew)
        {
            await message.Channel.SendMessageAsync($"Posted daily summary for **{result.Date}**. Thread: <#{result.ThreadId}>.");
        }
        else
        {
            await message.Channel.SendMessageAsync($"Daily summary for **{result.Date}** already exists. Thread: <#{result.ThreadId}>. Use `{_config.Prefix}prediction summary --refresh` to rerun it.");
        }
    }

    private string GetHelp()
    {
        return $"Stonks Bot (prefix `{_config.Prefix}`)\n" +
               $"`{_config.Prefix}prediction add <query> [--start YYYY-MM-DD]`\n" +
               $"`{_config.Prefix}prediction pick <n>`\n" +
               $"`{_config.Prefix}prediction start <ticker> <YYYY-MM-DD>`\n" +
               $"`{_config.Prefix}prediction remove <ticker>`\n" +
               $"`{_config.Prefix}prediction list`\n" +
               $"`{_config.Prefix}prediction show <ticker>`\n" +
               $"`{_config.Prefix}prediction summary [--refresh]`\n" +
               $"`{_config.Prefix}prediction help`\n" +
               $"\nDaily research: `why <ticker>` or `{_config.Prefix}why <ticker>` inside the latest daily thread.";
    }
}
