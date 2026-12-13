using System.Text.Json;
using Odyssey.Context;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The MariaDB version is pinned once, in <see cref="OdysseyDatabase.MariaDbVersion"/> (issue #718, DU-7). The image tags
/// the Compose and Aspire stacks and the tests run cannot name that constant, so this ties them to it: an upgrade changes all three or fails.
/// Needs no Docker.
/// </summary>
[Trait("Category", "SourceLint")]
public class MariaDbVersionParityTests
{
    private static string ExpectedImage => $"mariadb:{OdysseyDatabase.MariaDbVersion.ToString(2)}";

    [Fact]
    public void The_compose_stack_runs_the_pinned_version() =>
        Assert.Contains($"image: {ExpectedImage}\n", SourceTree.ReadAllText("docker-compose.yml").ReplaceLineEndings("\n"), StringComparison.Ordinal);

    [Fact]
    public void The_aspire_stack_runs_the_pinned_version()
    {
        using var appsettings = JsonDocument.Parse(
            SourceTree.ReadAllText("Odyssey.AppHost", "appsettings.json"),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var version = appsettings.RootElement.GetProperty("Aspire").GetProperty("MariaDb").GetProperty("Version").GetString();

        Assert.Equal(OdysseyDatabase.MariaDbVersion.ToString(2), version);
    }

    [Fact]
    public void The_testcontainers_fixture_runs_the_pinned_version() =>
        Assert.Equal(MariaDbFixture.Image, ExpectedImage);
}
