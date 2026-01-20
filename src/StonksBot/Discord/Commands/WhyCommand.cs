using Discord.WebSocket;
using StonksBot.Config;
using StonksBot.Data.Repos;
using StonksBot.Services.News;

namespace StonksBot.Discord.Commands;

public sealed class WhyCommand
{
    private readonly EnvConfig _config;
    private readonly DailyPostsRepo _dailyPosts;
    private readonly INewsProvider _news;

    public WhyCommand(EnvConfig config, DailyPostsRepo dailyPosts, INewsProvider news)
    {
        _config = config;
        _dailyPosts = dailyPosts;
        _news = news;
    }

    public async Task HandleAsync(DiscordSocketClient client, SocketMessage message, List<string> args, bool invokedWithPrefix)
    {
        var ticker = args.Count > 0 ? args[0].Trim().ToUpperInvariant() : string.Empty;
        if (string.IsNullOrWhiteSpace(ticker))
        {
            await message.Channel.SendMessageAsync($"Usage: `{_config.Prefix}why <ticker>`");
            return;
        }

        var latest = await _dailyPosts.GetLatestAsync();
        if (latest == null)
        {
            await message.Channel.SendMessageAsync($"No daily thread found yet. Run `{_config.Prefix}prediction summary` to create today's thread.");
            return;
        }

        if (!ulong.TryParse(latest.ThreadId, out var latestThreadId))
        {
            await message.Channel.SendMessageAsync("Daily thread is misconfigured.");
            return;
        }

        if (message.Channel.Id != latestThreadId)
        {
            await message.Channel.SendMessageAsync($"Please ask inside the latest daily thread: <#{latestThreadId}>.");
            return;
        }

        List<NewsItem> items;
        try
        {
            items = await _news.GetLatestNewsAsync(ticker, maxItems: 5);
        }
        catch (Exception ex)
        {
            await message.Channel.SendMessageAsync($"News lookup failed: {ex.Message}");
            return;
        }

        if (items.Count == 0)
        {
            await message.Channel.SendMessageAsync($"No recent sources found for **{ticker}**.");
            return;
        }

        var lines = new List<string>();
        lines.Add($"Here are recent headlines for **{ticker}** (sources only):");
        foreach (var item in items)
        {
            var source = string.IsNullOrWhiteSpace(item.Source) ? "" : $" ({item.Source})";
            lines.Add($"- {item.Headline}{source}: {item.Url}");
        }

        await message.Channel.SendMessageAsync(string.Join("\n", lines));
    }
}
