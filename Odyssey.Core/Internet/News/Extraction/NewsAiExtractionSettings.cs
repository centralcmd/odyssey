using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Core.Ai;
using Odyssey.Dtos;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>
/// The AI full-article extraction settings (issue #605 Phase 2, §8): the integration switch and the household's daily
/// cap. Both read live and never cached, by the API at request time and by the worker right before it sends.
/// </summary>
public interface INewsAiExtractionSettingsLookup
{
    /// <summary>The switch; any failure reads as off (fail closed).</summary>
    Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The daily cap. An absent row is the compiled default; a stored value outside its pair is clamped to the nearer
    /// bound; an unparseable value or a failed read is the smallest bound, so a fault never raises the budget.
    /// </summary>
    Task<int> GetMaxPerDayAsync(CancellationToken cancellationToken = default);
}

public sealed class NewsAiExtractionSettingsLookup(OdysseyContext context, ILogger<NewsAiExtractionSettingsLookup> logger)
    : INewsAiExtractionSettingsLookup
{
    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var value = await ReadAsync(SystemSettingsKeys.NewsAiExtractionEnabled, cancellationToken);
            if (value is null)
            {
                return SystemSettingsDefaults.NewsAiExtractionEnabled;
            }

            if (bool.TryParse(value, out var parsed))
            {
                return parsed;
            }

            logger.LogError("The stored news AI extraction flag is not a boolean; treating AI extraction as disabled.");
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A fallback of true would let a failed settings read be the reason a page left the deployment.
            logger.LogError(ex, "Reading the news AI extraction flag failed; treating AI extraction as disabled.");
            return false;
        }
    }

    public async Task<int> GetMaxPerDayAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var value = await ReadAsync(SystemSettingsKeys.NewsAiExtractionMaxPerDay, cancellationToken);
            if (value is null)
            {
                return SystemSettingsDefaults.NewsAiExtractionMaxPerDay;
            }

            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return Math.Clamp(parsed, SystemSettingsBounds.NewsAiExtractionMaxPerDayMin, SystemSettingsBounds.NewsAiExtractionMaxPerDayMax);
            }

            logger.LogError("The stored news AI extraction day cap is not a number; using the smallest cap.");
            return SystemSettingsBounds.NewsAiExtractionMaxPerDayMin;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Reading the news AI extraction day cap failed; using the smallest cap.");
            return SystemSettingsBounds.NewsAiExtractionMaxPerDayMin;
        }
    }

    private Task<string?> ReadAsync(string key, CancellationToken cancellationToken) =>
        context.SystemSettings.AsNoTracking()
            .Where(row => row.Key == key)
            .Select(row => row.Value)
            .FirstOrDefaultAsync(cancellationToken);
}

/// <summary>
/// The disclosure of an AI extraction (issue #605 §5.6, §7.9a): its version token and the consent sentence the server
/// renders for it. News-owned: the same snapshot fields as recipe import's, plus the news prompt version, so a prompt
/// change asks for consent again. The client echoes the version and affirms; it never sends consent text.
/// </summary>
public static class NewsAiExtractionDisclosure
{
    /// <summary>The prompt and tool contract (§13). Bump it whenever either changes.</summary>
    public const string PromptVersion = "news-extract-1";

    /// <summary>How the consent was given, stored on every transfer row.</summary>
    public const string ConsentMethod = "Per-request checkbox";

    private const char Separator = '\u001f';

    private const int Length = NewsLimits.MaxDisclosureVersionLength;

    /// <summary>Bumped whenever <see cref="ConsentText"/>'s wording changes, so an open consent gate is refused.</summary>
    private const string ConsentTemplateVersion = "consent/1";

    /// <summary>Whether a snapshot can be shown, consented to and sent under: read cleanly, with a model and an address.</summary>
    public static bool IsUsable(AiProcessorSettings settings) =>
        !settings.ReadFailed && !settings.IsDegraded && settings.Model is not null && AiDestination.Host(settings.BaseUrl) is { Length: > 0 };

    /// <summary>The version for one settings snapshot; empty when the snapshot is unusable.</summary>
    public static string Compute(AiProcessorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!IsUsable(settings))
        {
            return string.Empty;
        }

        var parts = new[]
        {
            "news-extraction", settings.Processor, settings.ProcessorRegion, settings.LawfulBasis, settings.PrivacyNoticeUrl,
            settings.Model!, AiDestination.Host(settings.BaseUrl)!, PromptVersion, ConsentTemplateVersion,
        };
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(Separator, parts)));
        return Base64Url.EncodeToString(digest)[..Length];
    }

    /// <summary>A null, blank or different echo is a mismatch, never a skip; so is any echo of an unusable snapshot.</summary>
    public static bool Matches(AiProcessorSettings settings, string? echoed) =>
        !string.IsNullOrWhiteSpace(echoed)
        && Compute(settings) is { Length: > 0 } current
        && string.Equals(current, echoed, StringComparison.Ordinal);

    /// <summary>The binding consent sentence, rendered from the same snapshot as the version; at most 1 024 characters.</summary>
    public static string ConsentText(AiProcessorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var sentence = new StringBuilder()
            .Append("I agree to send the title and text of this article's web page to ")
            .Append(settings.Processor).Append(" (").Append(settings.ProcessorRegion)
            .Append(") so it can extract the full article. Nothing else is sent: no account details and no list of my feeds.")
            .Append(" Lawful basis: ").Append(settings.LawfulBasis).Append('.')
            .Append(" If the service is busy, the request is sent once more.")
            .ToString();
        return sentence.Length > 1024 ? sentence[..1024] : sentence;
    }
}
