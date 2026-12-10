using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Odyssey.Client.Authorization;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Client.Pages.Dashboards;

public partial class LibraryDashboard
{
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;
    [Inject] private IRenderInteractivity Interactivity { get; set; } = default!;

    private bool _canReadNews;
    private bool _canUpdateNews;

    protected override async Task OnInitializedAsync()
    {
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        var user = await AuthenticationStateProvider.GetUserAsync();
        _canReadNews = user.HasPermission(PermissionClaims.NewsRead);
        _canUpdateNews = user.HasPermission(PermissionClaims.NewsUpdate);
    }
}
