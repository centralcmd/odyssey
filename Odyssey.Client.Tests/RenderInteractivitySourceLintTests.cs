using System.Text.RegularExpressions;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Client code asks <c>IRenderInteractivity</c> whether it renders interactively; it never calls
/// <c>OperatingSystem.IsBrowser()</c> itself. A hard check is false under bUnit too, so a component that makes
/// it cannot have its load path rendered by any test, and a second seam beside the injected one splits the
/// answer a test context gives.
/// </summary>
[Trait("Category", "SourceLint")]
public class RenderInteractivitySourceLintTests
{
    private static readonly Regex DirectCheck = new(@"\bOperatingSystem\s*\.\s*IsBrowser\s*\(", RegexOptions.Compiled);

    /// <summary>The service's browser implementation, the one place that must ask the runtime.</summary>
    private static readonly string[] Allowed = [Path.Combine("Services", "RenderInteractivity.cs")];

    [Fact]
    public void No_client_code_calls_OperatingSystem_IsBrowser_outside_the_interactivity_service()
    {
        var offenders = ClientSource.SourceFiles()
            .Where(file => !Allowed.Contains(ClientSource.Relative(file)))
            .SelectMany(file =>
            {
                var code = SourceLint.ReadWithoutComments(file);
                return DirectCheck.Matches(code)
                    .Select(match => $"{ClientSource.Relative(file)}:{SourceLint.LineAt(code, match.Index)}");
            })
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Inject IRenderInteractivity and read IsInteractive instead of calling OperatingSystem.IsBrowser():\n"
                + string.Join("\n", offenders));
    }

    [Fact]
    public void The_allowed_implementation_still_makes_the_check()
    {
        // Keeps the allow-list honest: if the implementation moves, the exemption must move with it.
        var code = SourceLint.ReadWithoutComments(Path.Combine(ClientSource.Root, Allowed[0]));

        Assert.Matches(DirectCheck, code);
    }
}
