using System.ComponentModel.DataAnnotations;
using Odyssey.Dtos;

namespace Odyssey.Core.Finance;

public class FileAnalysisOptions
{
    public const string SectionName = "FileAnalysis";

    // Read from the system-settings store, not from here (issue #439): the kill switch through
    // IFileAnalysisSettingsLookup.IsEnabledAsync (deliberately NOT on FileAnalysisSettings, so it cannot
    // be consumed from a cache) and the model and destination through the per-run snapshot, passed to the
    // provider as FileAnalysisTarget so the value a request was built with is the value stamped on the job.
    //
    // These three are documentation of record — the one place a reader can see what the values are
    // without reading a migration — and their initialisers name the SHARED constants rather than
    // restating literals, so that documentation cannot drift from the seed.
    public bool Enabled { get; set; } = SystemSettingsDefaults.FileAnalysisEnabled;
    public string BaseUrl { get; set; } = SystemSettingsDefaults.FileAnalysisBaseUrl;
    // No ApiKey property: the key lives in the encrypted secret store (SecretSettingKeys.FileAnalysisApiKey,
    // issue #445) and is attached per request by FileAnalysisApiKeyHandler. Unlike the plaintext settings
    // above it is not kept as documentation of record: a property here would be a fallback waiting to be
    // written, and an unreadable row must never resolve to a configured value.
    public string Model { get; set; } = SystemSettingsDefaults.FileAnalysisModel;
    // Stays in deploy-time config (issue #434): consumed once at startup inside
    // .AddStandardResilienceHandler(), so a runtime value could never reach a live pipeline — and worse
    // than inert, since the options validator rejects the handler unless SamplingDuration >= 2x
    // AttemptTimeout. Contrast Match.TimeoutSeconds below, which IS per-call and is a setting.
    //
    // Bounded (issue #444 v4): the worker runs one job per tick inside RunOnceAsync, so the whole provider
    // budget (2 × this, see FileAnalysisJobTiming) plus the blob load must stay under the background-jobs
    // page's 300 s not-ticking threshold. ValidateOnStart in both hosts makes an out-of-range value a
    // startup failure rather than a silently stalled worker.
    [Range(FileAnalysisJobTiming.MinTimeoutSeconds, FileAnalysisJobTiming.MaxTimeoutSeconds)]
    public int TimeoutSeconds { get; set; } = 120;
    // No prompt properties: the template is an embedded resource with its version a const beside it
    // (EmbeddedFileAnalysisPromptTemplate, issue #444), so the API that stamps a job and the worker that
    // sends it cannot hold different prompts. A property here would read like a working override.
    //
    // A setting (issue #434 key 1), read through IFileAnalysisSettingsLookup and passed to the provider as
    // a parameter, so the value a request was built with is the value stamped on the job. Nothing reads
    // this property — the lookup resolves its own fallback from SystemSettingsDefaults — so it is
    // documentation of record, initialised from the shared constant so it cannot drift from the seed.
    public int MaxTokens { get; set; } = SystemSettingsDefaults.FileAnalysisMaxTokens;
    // A setting (issue #421), read through IFileAnalysisSettingsLookup; kept here only as the compiled fallback.
    public int MaxFutureTransactionDays { get; set; } = 90;

    // ── Privacy / consent disclosure (the analysis transfer goes to a third party) ──
    public string Processor { get; set; } = "Anthropic";
    public string ProcessorRegion { get; set; } = "United States";
    // The disclosure values and the lawful basis are settings (issue #421), served to the consent gate by
    // GET /api/file-analysis/disclosure; these are only compiled fallbacks for a degraded read.
    public string LawfulBasis { get; set; } = "Consent · GDPR Art. 6(1)(a)";
    public string PrivacyNoticeUrl { get; set; } = "https://www.anthropic.com/legal/privacy";

    // ── AI matching step (issue #266) ──
    //
    // There is no FileAnalysis:Match section in appsettings.json: both values are settings, and binding
    // an absent section is the expected case. The class stays as documentation of record — the one place
    // a reader can see these values without reading a migration. Matching is never skipped for vocabulary
    // size (issue #433).
    public MatchOptions Match { get; set; } = new();
}

public class MatchOptions
{
    /// <summary>A returned match ≥ this is auto-linked (MatchMethod=Llm); below it is a suggestion only.</summary>
    public double AutoLinkThreshold { get; set; } = 0.60;

    /// <summary>
    /// Hard per-match-call timeout; on timeout ⇒ MatchStatus = Failed and manual fallback.
    /// Database-backed (issue #434); documentation of record, as above.
    ///
    /// <para>
    /// Not to be confused with <see cref="FileAnalysisOptions.TimeoutSeconds"/>, which stays in
    /// deploy-time config: that one is consumed ONCE at startup by the resilience handler, so a
    /// runtime value could never reach a live pipeline, and the options validator additionally rejects
    /// the handler unless <c>SamplingDuration &gt;= 2 x AttemptTimeout</c>. This one is per-call.
    /// </para>
    /// </summary>
    public int TimeoutSeconds { get; set; } = SystemSettingsDefaults.FileAnalysisMatchTimeoutSeconds;
}
