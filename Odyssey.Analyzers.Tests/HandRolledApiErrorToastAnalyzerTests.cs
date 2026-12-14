using Xunit;
namespace Odyssey.Analyzers.Tests;

public class HandRolledApiErrorToastAnalyzerTests
{
    // Stand-ins with the real full names: the analyzer matches on those, not on the assemblies.
    private const string Stubs = """
        namespace MudBlazor
        {
            public enum Severity { Error }
            public interface ISnackbar { void Add(string message, Severity severity); }
        }
        namespace Odyssey.ApiClient
        {
            public readonly struct ApiResult { public string? Error => null; }
            public readonly struct ApiResult<T> { public string? Error => null; }
        }
        namespace Odyssey.Client.Services
        {
            public static class ApiInteropExtensions
            {
                public static void Toast(this Odyssey.ApiClient.ApiResult result, MudBlazor.ISnackbar snackbar, string lead) =>
                    snackbar.Add($"{lead}: {result.Error}", MudBlazor.Severity.Error);
            }
        }
        """;

    [Theory]
    [InlineData("Odyssey.ApiClient.ApiResult r")]
    [InlineData("Odyssey.ApiClient.ApiResult<string> r")]
    public async Task A_toast_that_interpolates_an_api_error_is_reported(string parameter)
    {
        var page = $$"""
            public class Page
            {
                public void Show(MudBlazor.ISnackbar snackbar, {{parameter}}) =>
                    snackbar.Add($"Unable to save: {r.Error}", MudBlazor.Severity.Error);
            }
            """;

        var diagnostic = Assert.Single(await AnalyzerHarness.RunAsync(new HandRolledApiErrorToastAnalyzer(), Stubs, page));
        Assert.Equal("ODY0002", diagnostic.Id);
    }

    [Theory]
    // Another value interpolated into a toast is not an API error.
    [InlineData("snackbar.Add($\"Saved {name}.\", MudBlazor.Severity.Error);")]
    // An Error property on some other type is not an ApiResult's.
    [InlineData("snackbar.Add($\"Failed: {other.Error}\", MudBlazor.Severity.Error);")]
    // The helper itself is the one place that writes the toast.
    [InlineData("r.Toast(snackbar, \"Unable to save\");")]
    public async Task Everything_else_is_not(string statement)
    {
        var page = $$"""
            using Odyssey.Client.Services;
            public class Other { public string? Error => null; }
            public class Page
            {
                public void Show(MudBlazor.ISnackbar snackbar, Odyssey.ApiClient.ApiResult r, Other other, string name)
                {
                    {{statement}}
                }
            }
            """;

        Assert.Empty(await AnalyzerHarness.RunAsync(new HandRolledApiErrorToastAnalyzer(), Stubs, page));
    }
}
