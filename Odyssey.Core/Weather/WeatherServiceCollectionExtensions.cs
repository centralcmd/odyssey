using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Core.Jobs;
using Odyssey.Core.SystemSettings;

namespace Odyssey.Core.Weather;

public static class WeatherServiceCollectionExtensions
{
    /// <summary>
    /// The weather fetch path (issue #348), shared by <c>Odyssey.Api</c> (on-demand reads and the Admin
    /// refresh) and <c>Odyssey.Worker</c> (the schedule), so both hosts fetch with the same clients.
    /// Needs <c>ISecretSettingsReader</c>, an <c>OdysseyContext</c> and <c>IMemoryCache</c> from the host.
    /// </summary>
    /// <remarks>
    /// The two MET clients follow the geocoding clients exactly: a compile-time base address, no redirects,
    /// gzip/deflate/brotli only (the size caps in <see cref="WeatherHttp"/> count inflated bytes), and every
    /// HttpClient logger removed — the outbound URL carries the coordinates (§7.7). The User-Agent carries the
    /// admin's contact and is set per request; the Frost credential is attached per request too.
    /// </remarks>
    public static IServiceCollection AddWeatherFetching(this IServiceCollection services)
    {
        services.AddScoped<IWeatherSettingsLookup, WeatherSettingsLookup>();
        services.AddSingleton<IWeatherPointRules, WeatherPointRules>();
        services.AddSingleton<IWeatherStationCatalogue, WeatherStationCatalogue>();
        services.AddScoped<WeatherFetchService>();
        services.AddSingleton<IWeatherFrostPause, WeatherFrostPause>();
        services.AddScoped<WeatherHourlyFetchService>();
        services.AddJobRunRecording();

        foreach (var (client, baseAddress) in new[]
        {
            (nameof(MetNorwayForecastSource), MetNorwayForecastSource.BaseAddress),
            (nameof(FrostObservationSource), FrostObservationSource.BaseAddress),
        })
        {
            services.AddHttpClient(client, http =>
                {
                    http.BaseAddress = new Uri(baseAddress);
                    // Each call enforces its own budget (5 s on demand, 10 s per scheduled attempt); this is a backstop.
                    http.Timeout = TimeSpan.FromSeconds(30);
                })
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                })
                .RemoveAllLoggers();
        }

        services.AddTransient<IWeatherForecastSource>(sp =>
            new MetNorwayForecastSource(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(MetNorwayForecastSource))));
        // The feed sources (issue #696) take the forecast's named client: no new registration (finding S4).
        services.AddSingleton<WeatherFeedProviderState>();
        services.AddTransient(sp => new MetAlertsSource(MetClient(sp), sp.GetRequiredService<WeatherFeedProviderState>()));
        services.AddTransient(sp => new MetSunSource(MetClient(sp)));
        services.AddTransient(sp => new MetMoonSource(MetClient(sp)));
        services.AddTransient(sp => new MetAirQualitySource(MetClient(sp)));
        services.AddScoped<WeatherFeedFetchService>();
        services.AddTransient<IWeatherObservationSource>(sp =>
            new FrostObservationSource(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(FrostObservationSource))));
        // The hourly calls (issue #724) take the daily Frost client: same host, same handler, no new registration.
        services.AddTransient<IWeatherHourlySource>(sp =>
            new FrostHourlySource(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(FrostObservationSource))));
        return services;
    }

    private static HttpClient MetClient(IServiceProvider services) =>
        services.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(MetNorwayForecastSource));

    /// <summary>
    /// The API's weather reads and the weather-point editor (issue #348). The history purge is a bulk delete on a
    /// real engine and tracked deletes when <paramref name="relationalDatabase"/> is false: the EF InMemory provider
    /// throws on <c>ExecuteDelete</c>.
    /// </summary>
    public static IServiceCollection AddWeatherReading(this IServiceCollection services, bool relationalDatabase)
    {
        services.AddScoped<WeatherReadService>();
        services.AddScoped<WeatherHistoryReadService>();
        services.AddScoped<WeatherBatchReadService>();
        services.AddScoped<WeatherFeedReadService>();
        services.AddScoped<WeatherPointService>();
        if (relationalDatabase)
        {
            services.AddScoped<IWeatherHistoryPurger, RelationalWeatherHistoryPurger>();
        }
        else
        {
            services.AddScoped<IWeatherHistoryPurger, TrackedWeatherHistoryPurger>();
        }

        return services;
    }
}
