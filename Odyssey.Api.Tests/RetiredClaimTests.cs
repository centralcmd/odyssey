using Odyssey.Dtos.Authorization;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// The one guard over retired permission-claim values (issue #727 merged the two weather guards of issue #387 AC 9
/// into it). A retired value must not come back as a <see cref="PermissionClaims"/> constant, and must not survive in
/// the client, the typed API client or the operator documentation: a survivor there is either a gate that can never
/// be satisfied again or documentation sending an operator after a claim no role holds.
/// <para>
/// That no role holds one follows from the first half: <c>AuthorizationPolicyTests.Every_role_claim_is_a_declared_permission_claim</c>
/// fails on any role claim that is not a declared constant, and <c>RoleClaimSeeder</c>, which reconciles
/// <c>AspNetRoleClaims</c> to that mapping, removals included, revokes it on its next run. The release notes and
/// <c>CHANGELOG.md</c> must name the values, so they are exempt: they live outside the scanned folders.
/// </para>
/// </summary>
[Trait("Category", "SourceLint")]
public class RetiredClaimTests
{
    /// <summary>
    /// Every retired claim value. Today that is the three issue #387 §7.2 renamed away; append a value here when a
    /// claim is retired.
    /// </summary>
    internal static readonly string[] RetiredClaimValues =
        ["weather.locations.read", "weather.locations.update", "weather.history.delete"];

    private static readonly string[] ScannedFolders = ["Odyssey.Client", "Odyssey.ApiClient", "docs"];

    private static readonly string[] ScannedExtensions = [".cs", ".razor", ".js", ".json", ".md", ".html", ".css"];

    [Fact]
    public void No_retired_claim_value_is_declared_or_named_in_the_client_the_api_client_or_the_docs()
    {
        var declared = typeof(PermissionClaims)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);
        Assert.Empty(declared.Intersect(RetiredClaimValues, StringComparer.Ordinal));

        var root = SourceTree.Root;
        var files = ScannedFolders
            .SelectMany(folder => SourceTree.Files(folder, "*"))
            .Where(path => ScannedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .ToList();
        Assert.NotEmpty(files);

        var hits = files
            .SelectMany(path =>
            {
                var text = File.ReadAllText(path);
                return RetiredClaimValues
                    .Where(value => text.Contains(value, StringComparison.Ordinal))
                    .Select(value => $"{Path.GetRelativePath(root, path)}: {value}");
            })
            .ToList();

        Assert.True(hits.Count == 0, "Retired claim values still present:\n" + string.Join("\n", hits));
    }
}
