using Xunit;
namespace Odyssey.Analyzers.Tests;

public class PositionalDtoRecordAnalyzerTests
{
    [Theory]
    [InlineData("namespace Odyssey.Dtos;\npublic sealed record Pair(int A, int B);")]
    [InlineData("namespace Odyssey.Dtos.Finance;\npublic sealed record Pair(int A, int B) { public int C { get; set; } }")]
    [InlineData("namespace Odyssey.Dtos.Journal;\npublic readonly record struct Pair(int A, int B);")]
    public async Task A_positional_record_in_the_dtos_is_reported(string source)
    {
        var diagnostic = Assert.Single(await AnalyzerHarness.RunAsync(new PositionalDtoRecordAnalyzer(), source));
        Assert.Equal("ODY0003", diagnostic.Id);
        Assert.StartsWith("'Pair' is a positional record", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("namespace Odyssey.Dtos;\npublic sealed record Pair { public int A { get; set; } }")]
    // Outside the DTOs a positional record is an ordinary C# choice.
    [InlineData("namespace Odyssey.Core;\npublic sealed record Pair(int A, int B);")]
    [InlineData("namespace Odyssey.DtosExtra;\npublic sealed record Pair(int A, int B);")]
    public async Task Everything_else_is_not(string source)
    {
        Assert.Empty(await AnalyzerHarness.RunAsync(new PositionalDtoRecordAnalyzer(), source));
    }
}
