using System.Globalization;

namespace StonksBot.Config;

public sealed class EnvConfig
{
    public string DiscordToken { get; init; } = string.Empty;
    public ulong StonksChannelId { get; init; }

    public string Timezone { get; init; } = "Australia/Brisbane";
    public int DailyPostHour { get; init; } = 8;
    public int DailyPostMinute { get; init; } = 30;

    public string Prefix { get; init; } = "!";

    public string PriceProvider { get; init; } = "finnhub";
    public string NewsProvider { get; init; } = "finnhub";

    public string? FinnhubApiKey { get; init; }
    public string? PolygonApiKey { get; init; }
    public string? AlphaVantageApiKey { get; init; }

    public string DbPath { get; init; } = "";

    public string LogLevel { get; init; } = "Information";

    public ulong? AdminRoleId { get; init; }
    public ulong? GuildId { get; init; }

    public static EnvConfig LoadAndValidate()
    {
        var missing = new List<string>();

        var token = GetRequired("DISCORD_TOKEN", missing);
        var channelIdStr = GetRequired("STONKS_CHANNEL_ID", missing);

        if (missing.Count > 0)
            throw new InvalidOperationException($"Missing required env vars: {string.Join(", ", missing)}");

        var timezone = Environment.GetEnvironmentVariable("TIMEZONE") ?? "Australia/Brisbane";

        var dbPath = Environment.GetEnvironmentVariable("DB_PATH");
        if (string.IsNullOrWhiteSpace(dbPath))
            dbPath = OperatingSystem.IsWindows() ? "data/stonksbot.db" : "/app/data/stonksbot.db";

        return new EnvConfig
        {
            DiscordToken = token,
            StonksChannelId = ParseUlong(channelIdStr, "STONKS_CHANNEL_ID"),
            Timezone = timezone,
            DailyPostHour = ParseInt(Environment.GetEnvironmentVariable("DAILY_POST_HOUR"), 8),
            DailyPostMinute = ParseInt(Environment.GetEnvironmentVariable("DAILY_POST_MINUTE"), 30),
            Prefix = Environment.GetEnvironmentVariable("PREFIX") ?? "!",
            PriceProvider = (Environment.GetEnvironmentVariable("PRICE_PROVIDER") ?? "finnhub").Trim().ToLowerInvariant(),
            NewsProvider = (Environment.GetEnvironmentVariable("NEWS_PROVIDER") ?? "finnhub").Trim().ToLowerInvariant(),
            FinnhubApiKey = Environment.GetEnvironmentVariable("FINNHUB_API_KEY"),
            PolygonApiKey = Environment.GetEnvironmentVariable("POLYGON_API_KEY"),
            AlphaVantageApiKey = Environment.GetEnvironmentVariable("ALPHAVANTAGE_API_KEY"),
            DbPath = dbPath,
            LogLevel = Environment.GetEnvironmentVariable("LOG_LEVEL") ?? "Information",
            AdminRoleId = ParseUlongOrNull(Environment.GetEnvironmentVariable("ADMIN_ROLE_ID")),
            GuildId = ParseUlongOrNull(Environment.GetEnvironmentVariable("GUILD_ID")),
        };
    }

    private static string GetRequired(string key, List<string> missing)
    {
        var value = Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrWhiteSpace(value))
        {
            missing.Add(key);
            return string.Empty;
        }

        return value;
    }

    private static int ParseInt(string? value, int defaultValue)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return parsed;

        return defaultValue;
    }

    private static ulong ParseUlong(string value, string name)
    {
        if (!ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            throw new InvalidOperationException($"Env var {name} must be a valid unsigned integer.");

        return parsed;
    }

    private static ulong? ParseUlongOrNull(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return parsed;

        return null;
    }
}
