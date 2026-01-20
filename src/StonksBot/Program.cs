using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Discord;
using Discord.WebSocket;
using Serilog;
using Serilog.Events;
using StonksBot.Config;
using StonksBot.Data;
using StonksBot.Data.Repos;
using StonksBot.Discord;
using StonksBot.Discord.Commands;
using StonksBot.Scheduler;
using StonksBot.Services.News;
using StonksBot.Services.Prices;
using StonksBot.Util;

DotNetEnv.Env.Load();

var envConfig = EnvConfig.LoadAndValidate();

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Is(Logger.ParseLogLevel(envConfig.LogLevel))
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File("logs/stonksbot-.log", rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
    .CreateLogger();

try
{
    var builder = Host.CreateDefaultBuilder(args)
        .UseSerilog()
        .ConfigureServices((context, services) =>
        {
            services.AddSingleton(envConfig);

            services.AddHttpClient();
            services.AddMemoryCache();

            services.AddSingleton(new DiscordSocketClient(new DiscordSocketConfig
            {
                GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent,
                LogGatewayIntentWarnings = false,
            }));
            services.AddSingleton<DiscordReadySignal>();
            services.AddSingleton<PendingPickStore>();

            services.AddSingleton<SqliteContext>();
            services.AddSingleton<Migrations>();

            services.AddSingleton<TrackedStocksRepo>();
            services.AddSingleton<DailyPostsRepo>();
            services.AddSingleton<DailySnapshotsRepo>();

            services.AddSingleton<CommandRouter>();
            services.AddSingleton<PredictionCommand>();
            services.AddSingleton<ShowcaseCommand>();
            services.AddSingleton<WhyCommand>();

            services.AddSingleton<IPriceProvider>(sp => PriceProviderFactory.Create(sp));
            services.AddSingleton<INewsProvider>(sp => NewsProviderFactory.Create(sp));

            services.AddSingleton<DailyPostService>();
            services.AddHostedService<DailyScheduler>();
            services.AddHostedService<BotHost>();
        });

    var host = builder.Build();

    using (var scope = host.Services.CreateScope())
    {
        var migrations = scope.ServiceProvider.GetRequiredService<Migrations>();
        await migrations.EnsureTablesExistAsync();
    }

    using (var scope = host.Services.CreateScope())
    {
        try
        {
            var prices = scope.ServiceProvider.GetRequiredService<IPriceProvider>();
            var targetUtc = new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.Zero);
            var quote = await prices.GetHistoricalDailyCloseAsync("NVDA", targetUtc);
            if (quote == null)
                Log.Warning("Startup price check failed: no historical close for NVDA on 2024-01-01");
            else
                Log.Information("Startup price check OK: NVDA close {Price} as-of {AsOf}", quote.Price, quote.AsOf);

            var current = await prices.GetQuoteAsync("NVDA");
            if (current == null)
                Log.Warning("Startup quote check failed: no quote for NVDA");
            else
                Log.Information("Startup quote check OK: NVDA quote {Price} as-of {AsOf}", current.Price, current.AsOf);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Startup price check failed");
        }
    }

    await host.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "StonksBot terminated unexpectedly");
}
finally
{
    await Log.CloseAndFlushAsync();
}
