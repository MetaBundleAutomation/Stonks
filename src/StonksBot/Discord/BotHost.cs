using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Hosting;
using Serilog;
using StonksBot.Config;

namespace StonksBot.Discord;

public sealed class BotHost : BackgroundService
{
    private readonly EnvConfig _config;
    private readonly CommandRouter _router;
    private readonly DiscordSocketClient _client;
    private readonly DiscordReadySignal _ready;
    private readonly Commands.ShowcaseCommand _showcase;

    public BotHost(EnvConfig config, CommandRouter router, DiscordSocketClient client, DiscordReadySignal ready, Commands.ShowcaseCommand showcase)
    {
        _config = config;
        _router = router;

        _client = client;
        _ready = ready;
        _showcase = showcase;

        _client.Log += msg =>
        {
            Log.Information("Discord: {Severity} {Source}: {Message}", msg.Severity, msg.Source, msg.Message);
            if (msg.Exception != null)
                Log.Error(msg.Exception, "Discord exception");
            return Task.CompletedTask;
        };

        _client.Ready += () =>
        {
            Log.Information("Discord client ready as {User}", _client.CurrentUser);
            _ready.SetReady();
            return Task.CompletedTask;
        };

        _client.MessageReceived += async message =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _router.HandleMessageAsync(_client, message);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Message handling failed");
                }
            });
        };

        _client.ButtonExecuted += async component =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _showcase.HandleComponentAsync(component);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Button handling failed");
                }
            });
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _client.LoginAsync(TokenType.Bot, _config.DiscordToken);
        await _client.StartAsync();

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await _client.StopAsync();
        }
    }
}
