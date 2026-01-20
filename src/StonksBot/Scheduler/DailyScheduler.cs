using Microsoft.Extensions.Hosting;
using Serilog;
using StonksBot.Config;
using StonksBot.Discord;
using TimeZoneConverter;

namespace StonksBot.Scheduler;

public sealed class DailyScheduler : BackgroundService
{
    private readonly EnvConfig _config;
    private readonly DiscordReadySignal _ready;
    private readonly DailyPostService _daily;

    public DailyScheduler(EnvConfig config, DiscordReadySignal ready, DailyPostService daily)
    {
        _config = config;
        _ready = ready;
        _daily = daily;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _ready.Ready;

        try
        {
            var tz = TZConvert.GetTimeZoneInfo(_config.Timezone);
            var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
            var localRun = new DateTime(localNow.Year, localNow.Month, localNow.Day, _config.DailyPostHour, _config.DailyPostMinute, 0, DateTimeKind.Unspecified);
            if (localNow >= new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localRun, tz), TimeSpan.Zero))
            {
                await _daily.EnsureDailyPostAsync(refresh: false, stoppingToken);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Daily scheduler catch-up failed");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var delay = GetDelayUntilNextRunUtc(DateTimeOffset.UtcNow, _config.Timezone, _config.DailyPostHour, _config.DailyPostMinute);
                Log.Information("Next daily post in {Delay}", delay);
                await Task.Delay(delay, stoppingToken);

                await _daily.EnsureDailyPostAsync(refresh: false, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Daily scheduler loop error");
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        }
    }

    private static TimeSpan GetDelayUntilNextRunUtc(DateTimeOffset utcNow, string timezone, int hour, int minute)
    {
        var tz = TZConvert.GetTimeZoneInfo(timezone);
        var localNow = TimeZoneInfo.ConvertTime(utcNow, tz);

        var todayLocalRun = new DateTime(localNow.Year, localNow.Month, localNow.Day, hour, minute, 0, DateTimeKind.Unspecified);
        var todayRunUtc = TimeZoneInfo.ConvertTimeToUtc(todayLocalRun, tz);

        if (utcNow < new DateTimeOffset(todayRunUtc, TimeSpan.Zero))
        {
            return new DateTimeOffset(todayRunUtc, TimeSpan.Zero) - utcNow;
        }

        var nextDay = localNow.Date.AddDays(1);
        var nextLocalRun = new DateTime(nextDay.Year, nextDay.Month, nextDay.Day, hour, minute, 0, DateTimeKind.Unspecified);
        var nextRunUtc = TimeZoneInfo.ConvertTimeToUtc(nextLocalRun, tz);

        return new DateTimeOffset(nextRunUtc, TimeSpan.Zero) - utcNow;
    }
}
