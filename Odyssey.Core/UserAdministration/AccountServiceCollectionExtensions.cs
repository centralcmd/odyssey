using Microsoft.Extensions.DependencyInjection;
using Odyssey.Core.FileExport;
using Odyssey.Core.Jobs;
using Odyssey.Core.Preferences;
using Odyssey.Core.Profiles;

namespace Odyssey.Core.UserAdministration;

public static class AccountServiceCollectionExtensions
{
    /// <summary>
    /// The account-level and administration services: users, profiles and profile images, preferences, the admin file
    /// export and the background-jobs page. Identity and display-name resolution are the host's to bind.
    /// </summary>
    public static IServiceCollection AddAccountAdministration(this IServiceCollection services)
    {
        services.AddScoped<UserAdministrationService>();
        services.AddScoped<ProfileService>();
        services.AddScoped<UserProfileImageService>();
        services.AddScoped<UserPreferencesService>();
        services.AddScoped<AdminFileExportService>();
        // The run log's read model and the manual run of every job (issue #409). The API runs no job on a timer.
        services.AddScoped<BackgroundJobsService>();
        return services;
    }
}
