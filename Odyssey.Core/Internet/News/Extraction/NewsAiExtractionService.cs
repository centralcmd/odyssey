using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Ai;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Extraction;

/// <summary>
/// The API side of AI full-article extraction (issue #605 Phase 2, §5.5–§5.6): the options and disclosure, and the
/// request, which checks the switch, the credential, the disclosure and the day cap, then queues the <c>Ai</c> row with
/// the disclosure version and destination it was consented under. The worker re-checks every one of them before it sends.
/// </summary>
public sealed class NewsAiExtractionService(
    OdysseyContext context,
    NewsArticleExtractionService extractions,
    IAiProcessorSettingsLookup processorSettings,
    INewsAiExtractionSettingsLookup settings,
    ISecretSettingsReader secrets,
    TimeProvider time,
    ILogger<NewsAiExtractionService> logger)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// The disclosure and limits (§5.6). <c>enabled</c> is the switch AND a readable credential AND a usable processor
    /// snapshot; when the snapshot is unusable the disclosure version is empty, which no request can match.
    /// </summary>
    public async Task<NewsAiExtractionOptions> GetOptionsAsync(CancellationToken cancellationToken)
    {
        var snapshot = await processorSettings.GetAsync(cancellationToken);
        var usable = NewsAiExtractionDisclosure.IsUsable(snapshot);
        var enabled = usable
            && await settings.IsEnabledAsync(cancellationToken)
            && await CredentialAsync(cancellationToken) == SecretReadState.Found;
        var cap = await settings.GetMaxPerDayAsync(cancellationToken);
        var committed = await NewsAiExtractionUsageCounter.CommittedAsync(context, Now, cancellationToken);
        return new NewsAiExtractionOptions
        {
            Enabled = enabled,
            Processor = snapshot.Processor,
            ProcessorRegion = snapshot.ProcessorRegion,
            LawfulBasis = snapshot.LawfulBasis,
            PrivacyNoticeUrl = snapshot.PrivacyNoticeUrl,
            DisclosureText = NewsAiExtractionDisclosure.ConsentText(snapshot),
            DisclosureVersion = NewsAiExtractionDisclosure.Compute(snapshot),
            MaxPerDay = cap,
            RemainingToday = Math.Max(0, cap - committed),
            MaxInputChars = NewsAiExtractionInput.Cap(snapshot.MaxTokens),
        };
    }

    /// <summary>
    /// Queues an AI extraction. <c>null</c> for an unknown or pending-deletion article. Consent must be <c>true</c> and the
    /// version the current one; an already queued or running row is returned unchanged.
    /// </summary>
    public async Task<NewsArticleExtractionSummary?> RequestAsync(
        Guid articleId, bool consent, string? disclosureVersion, string userId, CancellationToken cancellationToken)
    {
        if (!consent)
        {
            throw new DomainValidationException("Confirm that the article page may be sent before starting the AI extraction.", null, "consent");
        }

        AiProcessorSettings? snapshot = null;
        return await extractions.RequestAsync(
            articleId,
            NewsExtractionMethod.Ai,
            NewsExtractionTrigger.User,
            userId,
            configure: row =>
            {
                row.RequestDisclosureVersion = NewsAiExtractionDisclosure.Compute(snapshot!);
                row.RequestBaseUrlOrigin = Truncate(AiDestination.Origin(snapshot!.BaseUrl), 256);
            },
            cancellationToken,
            validate: async ct => snapshot = await ValidateAsync(disclosureVersion, ct));
    }

    private async Task<AiProcessorSettings> ValidateAsync(string? disclosureVersion, CancellationToken cancellationToken)
    {
        if (!await settings.IsEnabledAsync(cancellationToken))
        {
            throw NewsErrors.AiExtractionDisabled();
        }

        var snapshot = await processorSettings.GetUncachedAsync(cancellationToken);
        if (!NewsAiExtractionDisclosure.IsUsable(snapshot))
        {
            logger.LogWarning("The AI processor settings are unusable; the AI extraction was refused.");
            throw NewsErrors.AiExtractionUnavailable();
        }

        var credential = await CredentialAsync(cancellationToken);
        if (credential != SecretReadState.Found)
        {
            // NotSet and Unreadable answer alike but are logged apart: one is a setup gap, the other a key-ring fault.
            logger.LogWarning("The AI provider credential is {State}; the AI extraction was refused.", credential);
            throw NewsErrors.AiExtractionUnavailable();
        }

        if (!NewsAiExtractionDisclosure.Matches(snapshot, disclosureVersion))
        {
            throw NewsErrors.AiExtractionDisclosureChanged();
        }

        var now = Now;
        var cap = await settings.GetMaxPerDayAsync(cancellationToken);
        if (await NewsAiExtractionUsageCounter.CommittedAsync(context, now, cancellationToken) >= cap)
        {
            throw NewsErrors.AiExtractionDailyCap(NewsAiExtractionUsageCounter.SecondsToNextDay(now));
        }

        return snapshot;
    }

    private async Task<SecretReadState> CredentialAsync(CancellationToken cancellationToken) =>
        (await secrets.GetAsync(SecretSettingKeys.FileAnalysisApiKey, cancellationToken)).State;

    private static string? Truncate(string? value, int max) => value is { Length: > 0 } v && v.Length > max ? v[..max] : value;
}
