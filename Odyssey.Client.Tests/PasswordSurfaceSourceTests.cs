using System.Text.RegularExpressions;
using Odyssey.Client.Auth;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The client-wide password rules (issue #405), which no render of one surface can see: the rule labels and the
/// minimum length are declared in <see cref="PasswordPolicy"/> alone, and that minimum tracks the server's. The
/// surfaces themselves are rendered in <see cref="PasswordSurfaceTests"/>.
/// </summary>
[Trait("Category", "SourceLint")]
public class PasswordSurfaceSourceTests
{
    private const string RulesComponent = "Components/OdsPasswordRules.razor";

    [Fact]
    public void OnlyOneComponentRendersAPasswordChecklist()
    {
        // The drift this ends was real and shipping: /account advertised "At least 6 characters" —
        // Identity's default — while registration enforced 16, so the page told users something the
        // server would reject.
        var renderers = ClientSource.SourceFiles()
            .Where(file => !IsFile(file, RulesComponent) && !IsFile(file, "Auth/PasswordPolicy.cs"))
            .Where(file => RuleLabels.Any(label => File.ReadAllText(file).Contains(label, StringComparison.Ordinal)))
            .Select(ClientSource.Relative)
            .ToList();

        Assert.True(renderers.Count == 0,
            "Password rule labels belong to PasswordPolicy alone; these re-declare them:\n"
            + string.Join('\n', renderers));
    }

    [Fact]
    public void NoFileOutsidePasswordPolicy_DeclaresAMinimumPasswordLength()
    {
        var declarations = ClientSource.SourceFiles()
            .Where(file => !IsFile(file, "Auth/PasswordPolicy.cs"))
            .Where(file => MinimumLengthDeclaration.IsMatch(File.ReadAllText(file)))
            .Select(ClientSource.Relative)
            .ToList();

        Assert.True(declarations.Count == 0,
            "A second minimum-length declaration can drift from the server's policy:\n"
            + string.Join('\n', declarations));
    }

    // ── The client policy tracks the server's ────────────────────────────────

    [Fact]
    public void TheClientMinimumLength_EqualsTheServersRequiredLength()
    {
        // The only lint here that reads outside the client tree, and deliberately so: the value it
        // guards is a mirror of a server setting, so checking the client half alone would let a
        // future server-side change desynchronise the displayed rules with the test still green.
        // The server half lives in Odyssey.Context, shared by the API and the migrations
        // job's bootstrap-admin seeder (issue #290) — it is no longer inline in Odyssey.Api/Program.cs.
        var policy = File.ReadAllText(
            SourceTree.File(Path.Combine("Odyssey.Context", "PasswordPolicy.cs")));
        var configured = Regex.Match(policy, @"RequiredLength\s*=\s*(\d+)\s*;");

        Assert.True(configured.Success,
            "Could not find RequiredLength in Odyssey.Context/PasswordPolicy.cs — "
            + "the client's PasswordPolicy.MinLength has nothing left to track.");
        Assert.Equal(PasswordPolicy.MinLength, int.Parse(configured.Groups[1].Value));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// The rule labels as <see cref="PasswordPolicy"/> declares them, matched case-sensitively so
    /// ordinary prose about passwords ("…must include an uppercase letter…") isn't mistaken for a
    /// second declaration of the rule set.
    /// </summary>
    private static readonly string[] RuleLabels =
    [
        "An uppercase letter", "A lowercase letter", "A symbol (!@#$",
    ];

    private static readonly Regex MinimumLengthDeclaration =
        new(@"[Mm]in(imum)?[_]?([Pp]assword)?[Ll]ength\s*=\s*\d+", RegexOptions.Compiled);

    private static bool IsFile(string absolutePath, string clientRelativePath) =>
        string.Equals(
            ClientSource.Relative(absolutePath),
            clientRelativePath.Replace('/', Path.DirectorySeparatorChar),
            StringComparison.Ordinal);
}
