using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The asset / liability allocation donuts live on the Dashboard alone. The Accounts overview carried
/// its own pair, but each slice stayed in its account's currency and the totals were summed without
/// conversion; the Dashboard's pair converts every slice into one currency the reader picks. This keeps
/// the Accounts overview from growing the pair back.
/// </summary>
[Trait("Category", "SourceLint")]
public class AccountsOverviewTests
{
    [Fact]
    public void AccountsOverview_CarriesNoAllocationDonuts()
    {
        var source = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "AccountsOverview.razor"));

        Assert.DoesNotContain("<OdsAllocationDonuts", source);
        Assert.DoesNotContain("<OdsDonut", source);
    }
}
