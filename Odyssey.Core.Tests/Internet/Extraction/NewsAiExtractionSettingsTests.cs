using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Ai;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Dtos;
using Xunit;

namespace Odyssey.Core.Tests.Internet.Extraction;

/// <summary>
/// The AI extraction settings lookup (fail closed, clamped) and the disclosure token (issue #605 §5.6, §7.9a, §8).
/// </summary>
public class NewsAiExtractionSettingsTests
{
    private static readonly AiProcessorSettings Snapshot = new(
        "Anthropic", "United States", "Consent", "https://www.anthropic.com/legal/privacy", "claude-sonnet-5",
        "https://api.anthropic.com", 8096, IsDegraded: false, ReadFailed: false);

    private static async Task<NewsAiExtractionSettingsLookup> LookupAsync(params (string Key, string Value)[] rows)
    {
        var context = TestContextFactory.Create();
        context.SystemSettings.RemoveRange(context.SystemSettings);
        foreach (var (key, value) in rows)
        {
            context.SystemSettings.Add(new SystemSetting { Key = key, Value = value, UpdatedAt = DateTime.UtcNow });
        }

        await context.SaveChangesAsync();
        return new NewsAiExtractionSettingsLookup(context, NullLogger<NewsAiExtractionSettingsLookup>.Instance);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    public async Task The_switch_ships_off_and_an_unusable_value_reads_off(string? stored, bool expected)
    {
        var lookup = stored is null
            ? await LookupAsync()
            : await LookupAsync((SystemSettingsKeys.NewsAiExtractionEnabled, stored));

        Assert.Equal(expected, await lookup.IsEnabledAsync());
    }

    [Theory]
    [InlineData(null, SystemSettingsDefaults.NewsAiExtractionMaxPerDay)]
    [InlineData("7", 7)]
    [InlineData("0", SystemSettingsBounds.NewsAiExtractionMaxPerDayMin)]
    [InlineData("50000", SystemSettingsBounds.NewsAiExtractionMaxPerDayMax)]
    [InlineData("many", SystemSettingsBounds.NewsAiExtractionMaxPerDayMin)]
    public async Task The_day_cap_defaults_clamps_and_reads_an_unusable_value_as_the_smallest_cap(string? stored, int expected)
    {
        var lookup = stored is null
            ? await LookupAsync()
            : await LookupAsync((SystemSettingsKeys.NewsAiExtractionMaxPerDay, stored));

        Assert.Equal(expected, await lookup.GetMaxPerDayAsync());
    }

    [Fact]
    public void The_disclosure_version_follows_every_disclosed_value_and_is_empty_for_an_unusable_snapshot()
    {
        var version = NewsAiExtractionDisclosure.Compute(Snapshot);

        Assert.Equal(NewsLimits.MaxDisclosureVersionLength, version.Length);
        Assert.Equal(version, NewsAiExtractionDisclosure.Compute(Snapshot with { MaxTokens = 1 }));
        foreach (var changed in new[]
        {
            Snapshot with { Processor = "Other" }, Snapshot with { ProcessorRegion = "EU" }, Snapshot with { LawfulBasis = "x" },
            Snapshot with { PrivacyNoticeUrl = "https://example.com" }, Snapshot with { Model = "claude-opus-5" },
            Snapshot with { BaseUrl = "https://gateway.example.com" },
        })
        {
            Assert.NotEqual(version, NewsAiExtractionDisclosure.Compute(changed));
        }

        Assert.Equal(string.Empty, NewsAiExtractionDisclosure.Compute(Snapshot with { IsDegraded = true }));
        Assert.Equal(string.Empty, NewsAiExtractionDisclosure.Compute(Snapshot with { Model = null }));
        Assert.True(NewsAiExtractionDisclosure.Matches(Snapshot, version));
        Assert.False(NewsAiExtractionDisclosure.Matches(Snapshot, null));
        Assert.False(NewsAiExtractionDisclosure.Matches(Snapshot, " "));
        Assert.False(NewsAiExtractionDisclosure.Matches(Snapshot with { ReadFailed = true }, string.Empty));
    }

    [Fact]
    public void The_consent_text_names_the_processor_the_basis_and_the_one_retry()
    {
        var text = NewsAiExtractionDisclosure.ConsentText(Snapshot);

        Assert.Contains("Anthropic (United States)", text, StringComparison.Ordinal);
        Assert.Contains("Lawful basis: Consent.", text, StringComparison.Ordinal);
        Assert.Contains("If the service is busy, the request is sent once more.", text, StringComparison.Ordinal);
        Assert.True(text.Length <= 1024);
    }

    [Fact]
    public void The_retry_after_of_the_day_cap_is_the_time_to_the_next_utc_midnight()
    {
        Assert.Equal(3600, NewsAiExtractionUsageCounter.SecondsToNextDay(new DateTime(2026, 11, 29, 23, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(86_400, NewsAiExtractionUsageCounter.SecondsToNextDay(new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc)));
    }
}
