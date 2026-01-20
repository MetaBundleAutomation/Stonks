using Serilog.Events;

namespace StonksBot.Util;

public static class Logger
{
    public static LogEventLevel ParseLogLevel(string? level)
    {
        if (string.IsNullOrWhiteSpace(level))
            return LogEventLevel.Information;

        return level.Trim().ToLowerInvariant() switch
        {
            "verbose" => LogEventLevel.Verbose,
            "debug" => LogEventLevel.Debug,
            "information" => LogEventLevel.Information,
            "info" => LogEventLevel.Information,
            "warning" => LogEventLevel.Warning,
            "warn" => LogEventLevel.Warning,
            "error" => LogEventLevel.Error,
            "fatal" => LogEventLevel.Fatal,
            _ => LogEventLevel.Information,
        };
    }
}
