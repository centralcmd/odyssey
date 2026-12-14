using Xunit;
namespace Odyssey.Analyzers.Tests;

public class FinanceDependsOnJournalAnalyzerTests
{
    private const string Journal = """
        namespace Odyssey.Core.Journal
        {
            public sealed class ContactService { }
        }
        namespace Odyssey.Dtos.Journal
        {
            public sealed class ExistingContact { }
        }
        """;

    [Theory]
    [InlineData("using Odyssey.Core.Journal;\nnamespace Odyssey.Core.Finance;\npublic class A { }")]
    [InlineData("namespace Odyssey.Core.Finance;\npublic class A { Odyssey.Core.Journal.ContactService? s; }")]
    [InlineData("using Contacts = Odyssey.Core.Journal.ContactService;\nnamespace Odyssey.Core.Finance.Sub;\npublic class A { Contacts? s; }")]
    // A block-scoped namespace is Finance code too.
    [InlineData("namespace Odyssey.Core.Finance\n{\n    public class A { Odyssey.Core.Journal.ContactService? s; }\n}")]
    [InlineData("namespace Odyssey.Core\n{\n    namespace Finance\n    {\n        public class A { Journal.ContactService? s; }\n    }\n}")]
    // An unused using above a block-scoped Finance namespace is still a dependency taken.
    [InlineData("using Odyssey.Core.Journal;\nnamespace Odyssey.Core.Finance\n{\n    public class A { }\n}")]
    [InlineData("using Odyssey.Core.Journal;\nnamespace Odyssey.Core\n{\n    namespace Finance\n    {\n        public class A { }\n    }\n}")]
    public async Task Finance_code_that_names_journal_is_reported(string finance)
    {
        var diagnostics = await AnalyzerHarness.RunAsync(new FinanceDependsOnJournalAnalyzer(), Journal, finance);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal("ODY0001", d.Id));
    }

    [Theory]
    // The DTO namespace of the same name is not the Core module.
    [InlineData("using Odyssey.Dtos.Journal;\nnamespace Odyssey.Core.Finance;\npublic class A { ExistingContact? c; }")]
    // A comment and a string that mention Journal bind nothing.
    [InlineData("namespace Odyssey.Core.Finance;\n// Odyssey.Core.Journal.ContactService\npublic class A { string s = \"Odyssey.Core.Journal\"; }")]
    // Journal naming Finance is the allowed direction.
    [InlineData("using Odyssey.Core.Journal;\nnamespace Odyssey.Core.Journal.Sub;\npublic class A { ContactService? s; }")]
    public async Task Everything_else_is_not(string source)
    {
        Assert.Empty(await AnalyzerHarness.RunAsync(new FinanceDependsOnJournalAnalyzer(), Journal, source));
    }
}
