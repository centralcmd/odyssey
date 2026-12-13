using Microsoft.Extensions.DependencyInjection;
using Odyssey.Core.Finance;
using Odyssey.Core.Journal.Avatar;
using Odyssey.Core.Journal.Geocoding;

namespace Odyssey.Core.Journal;

/// <summary>
/// The Journal module's request-scoped services, registered by the API. No feature toggle: every capability here is
/// gated by permission claims only.
/// </summary>
public static class JournalServiceCollectionExtensions
{
    /// <summary>
    /// Contacts (with vCard and avatars), journal entries, tags and tasks. <see cref="IContactLookup"/> is Finance's
    /// interface with the Journal implementation, which keeps the module boundary one-directional in code (issue #311).
    /// </summary>
    public static IServiceCollection AddJournal(this IServiceCollection services)
    {
        services.AddScoped<ContactService>();
        services.AddScoped<ContactVCardService>();
        services.AddScoped<ContactAvatarService>();
        services.AddScoped<IContactLookup, ContactLookup>();
        services.AddScoped<JournalEntryService>();
        services.AddScoped<JournalEntryIcsService>();
        services.AddScoped<JournalTagService>();
        services.AddScoped<JournalTaskService>();
        services.AddScoped<JournalTaskTagService>();
        services.AddScoped<TaskIcsService>();
        return services;
    }

    /// <summary>
    /// The photo library (issue #321). <see cref="IPhotoLookup"/> is the narrow read surface journal entries and
    /// recipes use to link library photos.
    /// </summary>
    public static IServiceCollection AddPhotos(this IServiceCollection services)
    {
        services.AddSingleton<IPhotoMetadataExtractor, PhotoMetadataExtractor>();
        services.AddScoped<PhotoMetadataService>();
        services.AddScoped<PhotoService>();
        services.AddScoped<PhotoTagService>();
        services.AddScoped<PhotoAlbumService>();
        services.AddScoped<IPhotoLookup, PhotoLookup>();
        return services;
    }

    /// <summary>Calendars, events, recurrence and <c>.ics</c> import/export (issue #323).</summary>
    public static IServiceCollection AddCalendar(this IServiceCollection services)
    {
        services.AddScoped<CalendarService>();
        services.AddScoped<CalendarEventService>();
        services.AddScoped<RecurrencePatternService>();
        services.AddScoped<CalendarIcsService>();
        return services;
    }

    /// <summary>
    /// Household locations and the place search (issue #350). Each geocoding client has a compile-time base address
    /// that no setting or input can change, follows no redirect, decompresses only gzip/deflate/brotli (the 256 KB
    /// response cap in <c>GeocodingHttp</c> counts inflated bytes) and has every HttpClient logger removed: the
    /// outbound URL carries the query, which the default handler logs would write at Information. No retries and no
    /// resilience handler: the client enforces a 3 s budget per provider, and a miss is a 503.
    /// </summary>
    public static IServiceCollection AddLocations(this IServiceCollection services)
    {
        services.AddScoped<LocationService>();
        services.AddScoped<LocationSearchService>();
        // A singleton: the size-limited search cache and the single-flight table must outlive a request.
        services.AddSingleton<LocationSearchCache>();

        foreach (var (client, baseAddress) in new[]
        {
            (nameof(KartverketLocationSearch), KartverketLocationSearch.BaseAddress),
            (nameof(OpenMeteoLocationSearch), OpenMeteoLocationSearch.BaseAddress),
        })
        {
            services.AddHttpClient(client, http =>
                {
                    http.BaseAddress = new Uri(baseAddress);
                    // The client's own linked token enforces the 3 s; this is only a backstop.
                    http.Timeout = TimeSpan.FromSeconds(10);
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("Odyssey/1.0 (+https://github.com/centralcmd/odyssey)");
                })
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    AutomaticDecompression = System.Net.DecompressionMethods.GZip
                        | System.Net.DecompressionMethods.Deflate
                        | System.Net.DecompressionMethods.Brotli,
                })
                .RemoveAllLoggers();
        }

        services.AddTransient<ILocationSearchSource>(sp =>
            new KartverketLocationSearch(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(KartverketLocationSearch))));
        services.AddTransient<ILocationSearchSource>(sp =>
            new OpenMeteoLocationSearch(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(OpenMeteoLocationSearch))));
        return services;
    }
}
