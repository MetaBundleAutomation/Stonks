using Discord.WebSocket;
using StonksBot.Config;
using StonksBot.Discord.Commands;

namespace StonksBot.Discord;

public sealed class CommandRouter
{
    private readonly EnvConfig _config;
    private readonly PredictionCommand _prediction;
    private readonly WhyCommand _why;
    private readonly ShowcaseCommand _showcase;

    public CommandRouter(EnvConfig config, PredictionCommand prediction, WhyCommand why, ShowcaseCommand showcase)
    {
        _config = config;
        _prediction = prediction;
        _why = why;
        _showcase = showcase;
    }

    public async Task HandleMessageAsync(DiscordSocketClient client, SocketMessage message)
    {
        if (message.Author.IsBot)
            return;

        var content = message.Content?.Trim();
        if (string.IsNullOrWhiteSpace(content))
            return;

        if (content.StartsWith(_config.Prefix, StringComparison.OrdinalIgnoreCase))
        {
            var withoutPrefix = content[_config.Prefix.Length..].Trim();
            if (string.IsNullOrWhiteSpace(withoutPrefix))
                return;

            var parts = SplitArgs(withoutPrefix);
            var command = parts.Count > 0 ? parts[0].ToLowerInvariant() : string.Empty;
            var args = parts.Count > 1 ? parts.Skip(1).ToList() : new List<string>();

            switch (command)
            {
                case "prediction":
                case "pred":
                    await _prediction.HandleAsync(client, message, args);
                    return;
                case "showcase":
                    await _showcase.HandleAsync(client, message, args);
                    return;
                case "why":
                    await _why.HandleAsync(client, message, args, invokedWithPrefix: true);
                    return;
                default:
                    return;
            }
        }

        if (content.StartsWith("why ", StringComparison.OrdinalIgnoreCase))
        {
            await _why.HandleAsync(client, message, new List<string> { content[4..].Trim() }, invokedWithPrefix: false);
        }
    }

    private static List<string> SplitArgs(string input)
    {
        return input
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }
}
