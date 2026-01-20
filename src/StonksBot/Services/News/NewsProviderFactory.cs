using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using StonksBot.Config;

namespace StonksBot.Services.News;

public static class NewsProviderFactory
{
    public static INewsProvider Create(IServiceProvider sp)
    {
        var config = sp.GetRequiredService<EnvConfig>();

        return config.NewsProvider switch
        {
            "finnhub" => new FinnhubNewsProvider(config, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IMemoryCache>()),
            "alphavantage" => new AlphaVantageNewsProvider(),
            _ => throw new InvalidOperationException($"Unsupported NEWS_PROVIDER '{config.NewsProvider}'.")
        };
    }
}
