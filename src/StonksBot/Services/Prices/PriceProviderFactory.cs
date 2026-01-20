using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using StonksBot.Config;

namespace StonksBot.Services.Prices;

public static class PriceProviderFactory
{
    public static IPriceProvider Create(IServiceProvider sp)
    {
        var config = sp.GetRequiredService<EnvConfig>();

        return config.PriceProvider switch
        {
            "polygon" => new PolygonPriceProvider(config, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IMemoryCache>()),
            "finnhub" => new FinnhubPriceProvider(config, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IMemoryCache>()),
            "alphavantage" => new AlphaVantagePriceProvider(),
            _ => throw new InvalidOperationException($"Unsupported PRICE_PROVIDER '{config.PriceProvider}'.")
        };
    }
}
