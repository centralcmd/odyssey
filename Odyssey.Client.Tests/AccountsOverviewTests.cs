using Bunit;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The asset / liability allocation donuts live on the Dashboard alone. The Accounts overview carried
/// its own pair, but each slice stayed in its account's currency and the totals were summed without
/// conversion; the Dashboard's pair converts every slice into one currency the reader picks. This keeps
/// the Accounts overview from growing the pair back, rendered with a summary that has assets and liabilities.
/// </summary>
public class AccountsOverviewTests
{
    [Fact]
    public void AccountsOverview_CarriesNoAllocationDonuts()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var cut = ctx.Render<AccountsOverview>(p => p.Add(o => o.Summary, new AccountSummary
        {
            TotalAccounts = 3,
            CountsByStatus = new AccountStatusCounts { Open = 2, Closed = 1 },
            CountsByType =
            [
                new AccountTypeCount { Type = AccountType.CheckingAccount, Count = 2 },
                new AccountTypeCount { Type = AccountType.Mortgage, Count = 1 },
            ],
            CombinedValue = 1000m,
        }));

        // The overview is its two breakdown tiles and nothing else.
        Assert.Equal(2, cut.FindComponents<OdsBreakdownTile>().Count);
        Assert.Empty(cut.FindComponents<OdsAllocationDonuts>());
        Assert.Empty(cut.FindComponents<OdsDonut>());
    }
}
