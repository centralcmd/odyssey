using System.Text.RegularExpressions;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>An upload names the area that owns it, so a finance host that forgot to would file its documents elsewhere.</summary>
[Trait("Category", "SourceLint")]
public class FinanceUploadAreaSourceLintTests
{
    [Fact]
    public void Every_finance_host_of_the_attach_dialog_stores_in_the_finance_area()
    {
        var hosts = Directory.EnumerateFiles(Path.Combine(ClientSource.Root, "Pages", "Finance"), "*.razor", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"<AttachDocumentsDialog\b.*?/>", RegexOptions.Singleline).Select(m => (File: Path.GetFileName(f), Tag: m.Value)))
            .ToList();

        Assert.NotEmpty(hosts);
        Assert.All(hosts, h => Assert.True(h.Tag.Contains("FileUploadArea.Finance", StringComparison.Ordinal), h.File));
    }
}
