using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Odyssey.Client.Authorization;
using Odyssey.Client.Layout;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Client.Pages.Dashboards;

public partial class JournalDashboard
{
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;
    [Inject] private NavigationManager NavigationManager { get; set; } = default!;
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    /// <summary>The viewer's clock, as a seam for bUnit.</summary>
    internal static Func<DateTime> LocalNow = static () => DateTime.Now;

    private bool _canReadWeather;
    private string _firstName = string.Empty;

    /// <summary>"/" has no page of its own (there is no Dashboard module): it redirects here.</summary>
    protected override void OnInitialized()
    {
        if (NavModel.NormalizePath(NavigationManager.ToBaseRelativePath(NavigationManager.Uri)).Length == 0)
        {
            NavigationManager.NavigateTo(NavModel.HomeHref, replace: true);
        }
    }

    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        var user = await AuthenticationStateProvider.GetUserAsync();
        _canReadWeather = user.HasPermission(PermissionClaims.WeatherRead);
        _firstName = FirstNameFrom(user.FindFirst(ClaimTypes.Name)?.Value ?? user.Identity?.Name ?? string.Empty);
    }

    private string Greeting => GreetingFor(LocalNow().Hour, _firstName);

    /// <summary>"Good morning" before noon, "afternoon" before six, else "evening", with the first name when known.</summary>
    internal static string GreetingFor(int hour, string firstName)
    {
        var partOfDay = hour < 12 ? "morning" : hour < 18 ? "afternoon" : "evening";
        return string.IsNullOrWhiteSpace(firstName) ? $"Good {partOfDay}" : $"Good {partOfDay}, {firstName}";
    }

    /// <summary>The first name from a display name or an email: its first part, capitalised.</summary>
    internal static string FirstNameFrom(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var local = raw.Split('@')[0];
        var first = local.Split('.', '_', '-', ' ').FirstOrDefault(p => p.Length > 0);
        if (string.IsNullOrEmpty(first))
        {
            return string.Empty;
        }

        return char.ToUpperInvariant(first[0]) + first[1..];
    }
}
