using Discord.WebSocket;
using Serilog;
using StonksBot.Config;
using StonksBot.Data.Repos;
using StonksBot.Discord.Commands;
using StonksBot.Services.Prices;
using StonksBot.Util;
using TimeZoneConverter;

namespace StonksBot.Scheduler;

public sealed record DailyPostResult(string Date, ulong MessageId, ulong ThreadId, bool CreatedNew);

public sealed class DailyPostService
{
    private readonly EnvConfig _config;
    private readonly DiscordSocketClient _client;
    private readonly TrackedStocksRepo _trackedStocks;
    private readonly DailyPostsRepo _dailyPosts;
    private readonly DailySnapshotsRepo _snapshots;
    private readonly IPriceProvider _prices;
    private readonly ShowcaseCommand _showcase;

    public DailyPostService(
        EnvConfig config,
        DiscordSocketClient client,
        TrackedStocksRepo trackedStocks,
        DailyPostsRepo dailyPosts,
        DailySnapshotsRepo snapshots,
        IPriceProvider prices,
        ShowcaseCommand showcase)
    {
        _config = config;
        _client = client;
        _trackedStocks = trackedStocks;
        _dailyPosts = dailyPosts;
        _snapshots = snapshots;
        _prices = prices;
        _showcase = showcase;
    }

    public async Task<DailyPostResult?> EnsureDailyPostAsync(bool refresh = false, CancellationToken ct = default)
    {
        var tz = TZConvert.GetTimeZoneInfo(_config.Timezone);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var date = localNow.ToString("yyyy-MM-dd");

        var existing = await _dailyPosts.GetByDateAsync(date);
        if (existing != null)
        {
            var messageId = ulong.Parse(existing.MessageId);
            var threadId = ulong.Parse(existing.ThreadId);

            if (!refresh)
                return new DailyPostResult(existing.Date, messageId, threadId, CreatedNew: false);

            var channelExisting = _client.GetChannel(_config.StonksChannelId) as SocketTextChannel;
            if (channelExisting == null)
            {
                Log.Error("STONKS_CHANNEL_ID {ChannelId} is not a text channel", _config.StonksChannelId);
                return new DailyPostResult(existing.Date, messageId, threadId, CreatedNew: false);
            }

            var refreshedText = BuildDailyAnnouncementText(date, threadId);

            var existingMessage = await channelExisting.GetMessageAsync(messageId);
            if (existingMessage == null)
            {
                Log.Warning("Daily message {MessageId} missing for {Date}; reposting.", messageId, date);

                var resent = await channelExisting.SendMessageAsync(refreshedText);
                var newThreadName = $"Stonks Bot Daily: {date}";
                var newThread = await channelExisting.CreateThreadAsync(newThreadName, message: resent);
                await newThread.SendMessageAsync("Ask `why <TICKER>` in this thread to get recent headlines + links.");

                await _dailyPosts.UpdateMessageAndThreadAsync(date, resent.Id.ToString(), newThread.Id.ToString());

                await PostPortfolioShowcasesAsync(date, tz, localNow, newThread.Id, ct);
                return new DailyPostResult(existing.Date, resent.Id, newThread.Id, CreatedNew: false);
            }

            var threadChannel = _client.GetChannel(threadId) as SocketThreadChannel;
            if (threadChannel == null)
            {
                Log.Warning("Daily thread {ThreadId} missing for {Date}; recreating.", threadId, date);
                var newThreadName = $"Stonks Bot Daily: {date}";
                var newThread = await channelExisting.CreateThreadAsync(newThreadName, message: existingMessage);
                await newThread.SendMessageAsync("Ask `why <TICKER>` in this thread to get recent headlines + links.");
                threadId = newThread.Id;
                await _dailyPosts.UpdateThreadIdAsync(date, threadId.ToString());
            }

            try
            {
                await channelExisting.ModifyMessageAsync(messageId, props => props.Content = refreshedText);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to modify daily message {MessageId}", messageId);
            }

            await PostPortfolioShowcasesAsync(date, tz, localNow, threadId, ct);

            return new DailyPostResult(existing.Date, messageId, threadId, CreatedNew: false);
        }

        var channel = _client.GetChannel(_config.StonksChannelId) as SocketTextChannel;
        if (channel == null)
        {
            Log.Error("STONKS_CHANNEL_ID {ChannelId} is not a text channel", _config.StonksChannelId);
            return null;
        }

        var messageText = BuildDailyAnnouncementText(date, null);
        var sent = await channel.SendMessageAsync(messageText);

        var threadName = $"Stonks Bot Daily: {date}";
        var thread = await channel.CreateThreadAsync(threadName, message: sent);

        await thread.SendMessageAsync("Ask `why <TICKER>` in this thread to get recent headlines + links.");

        try
        {
            await channel.ModifyMessageAsync(sent.Id, props => props.Content = BuildDailyAnnouncementText(date, thread.Id));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to update daily announcement message with thread link");
        }

        await PostPortfolioShowcasesAsync(date, tz, localNow, thread.Id, ct);

        await _dailyPosts.InsertAsync(date, sent.Id.ToString(), thread.Id.ToString(), DateTimeOffset.UtcNow.ToString("o"));

        return new DailyPostResult(date, sent.Id, thread.Id, CreatedNew: true);
    }

    private static string BuildDailyAnnouncementText(string date, ulong? threadId)
    {
        if (threadId.HasValue && threadId.Value != 0)
            return $"**Stonks Bot Daily Summary ({date})**\nThread: <#{threadId.Value}>";

        return $"**Stonks Bot Daily Summary ({date})**";
    }

    private async Task PostPortfolioShowcasesAsync(string date, TimeZoneInfo tz, DateTimeOffset localNow, ulong threadId, CancellationToken ct)
    {
        var thread = _client.GetChannel(threadId) as SocketThreadChannel;
        if (thread == null)
        {
            Log.Warning("Thread {ThreadId} not found while posting portfolio showcases", threadId);
            return;
        }

        var stocks = await _trackedStocks.GetActiveAsync();
        if (stocks.Count == 0)
        {
            await thread.SendMessageAsync("No tracked stocks yet. Use `!prediction add <ticker>`.");
            return;
        }

        var perStock = new List<(TrackedStock stock, Quote? quote, decimal pct)>();
        foreach (var s in stocks)
        {
            Quote? quote = null;
            try
            {
                quote = await _prices.GetQuoteAsync(s.Ticker, ct);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Price fetch failed for {Ticker}", s.Ticker);
            }

            var current = quote?.Price;
            decimal pct = 0;
            if (current.HasValue && s.AddedPrice != 0)
                pct = (current.Value - s.AddedPrice) / s.AddedPrice * 100m;

            perStock.Add((s, quote, pct));

            if (quote != null)
                await _snapshots.UpsertAsync(date, s.Ticker, quote.Price, pct);
        }

        var avg = perStock.Average(x => x.pct);
        var topGainers = perStock.OrderByDescending(x => x.pct).Take(3).ToList();
        var topLosers = perStock.OrderBy(x => x.pct).Take(3).ToList();

        var summaryLines = new List<string>
        {
            $"**Portfolio Summary ({date})**",
            $"**Portfolio (equal-weighted):** {Formatting.Percent(avg)}",
            "**Top gainers:** " + string.Join(", ", topGainers.Select(x => $"{x.stock.Ticker} ({Formatting.Percent(x.pct)})")),
            "**Top losers:** " + string.Join(", ", topLosers.Select(x => $"{x.stock.Ticker} ({Formatting.Percent(x.pct)})")),
        };

        await thread.SendMessageAsync(string.Join("\n", summaryLines));

        var orderedStocks = stocks
            .OrderBy(s => DateTimeOffset.Parse(s.AddedAt))
            .ToList();

        foreach (var s in orderedStocks)
        {
            var ok = await _showcase.TrySendPortfolioShowcaseAsync(threadId, s.Ticker, localNow, tz, ct);
            if (!ok)
                await thread.SendMessageAsync($"Could not build showcase for **{s.Ticker}**.");

            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }
    }
}
