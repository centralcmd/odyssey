using Odyssey.Dtos;
using Odyssey.Context;
using Odyssey.Dtos.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ContextJobStatus = Odyssey.Context.FileAnalysisJobStatus;
using ContextReviewStatus = Odyssey.Context.CandidateTransactionReviewStatus;
using ContextAnalyzerProvider = Odyssey.Context.AnalyzerProvider;
using ContextMatchMethod = Odyssey.Context.MatchMethod;
using DtoJobStatus = Odyssey.Dtos.Finance.FileAnalysisJobStatus;
using DtoReviewStatus = Odyssey.Dtos.Finance.CandidateTransactionReviewStatus;
using DtoMatchStatus = Odyssey.Dtos.Finance.FileAnalysisMatchStatus;
using DtoMatchMethod = Odyssey.Dtos.Finance.MatchMethod;
using Context = Odyssey.Context;

namespace Odyssey.Core.Finance;

public partial class FileAnalysisService
{
    private readonly OdysseyContext context;
    private readonly IFileAnalysisProvider provider;
    private readonly IContactLookup contactLookup;
    private readonly IFileAnalysisSettingsLookup settingsLookup;
    private readonly ILogger<FileAnalysisService> logger;
    private readonly TimeProvider timeProvider;
    private readonly FileAnalysisJobQueue queue;
    private readonly IFileAnalysisPromptTemplate promptTemplate;

    public FileAnalysisService(
        OdysseyContext context,
        IFileAnalysisProvider provider,
        IContactLookup contactLookup,
        IFileAnalysisSettingsLookup settingsLookup,
        ILogger<FileAnalysisService> logger,
        FileAnalysisJobQueue queue,
        IFileAnalysisPromptTemplate promptTemplate,
        TimeProvider? timeProvider = null)
    {
        this.queue = queue;
        this.promptTemplate = promptTemplate;
        this.context = context;
        this.provider = provider;
        this.contactLookup = contactLookup;
        this.settingsLookup = settingsLookup;
        this.logger = logger;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Validates, records the consent and ENQUEUES an extraction (issue #444): the job is saved
    /// <c>Queued</c> with every consent stamp, and nothing is sent here. <c>Odyssey.Worker</c> claims it,
    /// re-checks the consent from an uncached settings read and only then transfers the document.
    /// </summary>
    public async Task<AnalyzeFileResponse> AnalyzeAsync(
        Guid accountId,
        Guid fileId,
        string requestedByUserId,
        AnalyzeFileRequest? consent = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureEnabledAsync(cancellationToken);

        // The metadata only: the bytes are the worker's to read, so the request stays fast whatever the size.
        var accountFile = await context.AccountFiles
            .Include(af => af.FileMetadata)
            .FirstOrDefaultAsync(
                af => af.AccountId == accountId && af.FileMetadataId == fileId,
                cancellationToken)
            ?? throw new DomainNotFoundException($"File {fileId} is not attached to account {accountId}.");

        if (accountFile.FileType != Context.AccountFileType.Statement)
        {
            throw new DomainValidationException("Only files of type Statement can be analyzed.");
        }

        var fileMetadata = accountFile.FileMetadata
            ?? throw new InvalidOperationException("File metadata could not be loaded.");

        // The analysis ceiling (issue #444 v4): the upload cap cannot bound the worker's memory, this does.
        if (fileMetadata.SizeBytes > FileAnalysisJobTiming.MaxAnalysisFileBytes)
        {
            throw new FileAnalysisTooLargeException(FileAnalysisJobTiming.MaxAnalysisFileBytes);
        }

        // Consent gate — analysis sends the complete document to a third-party AI processor, so a
        // per-document consent is a hard precondition (GDPR Art. 6(1)(a)), not a UI affordance. The
        // affirmed text is captured verbatim on the job for the audit log.
        if (consent?.ConsentAcknowledged != true)
        {
            throw new DomainValidationException("Consent is required before sending this document to the external AI provider.");
        }

        // One snapshot, read once: every stamp below describes one coherent moment.
        var settings = await settingsLookup.GetAsync(cancellationToken);

        // Issue #433: a failed settings read knows nothing, including the guidance flags the disclosure
        // version covers, so consent cannot be verified against it. 503, never a misleading 409.
        if (settings.ReadFailed)
        {
            throw new FileAnalysisUnavailableException();
        }

        // Refuse rather than substitute when the model or the destination is unusable — see
        // RequireTarget. Evaluated BEFORE the disclosure-version check, so a misconfigured instance
        // answers 503 rather than leaking disclosure state through a 409.
        var target = RequireTarget(settings);

        // The consent the user affirmed is bound to the disclosure they were shown (issue #439 §5.3c).
        // A mismatch (or a missing echo) is a 409 here, before any job row exists.
        if (!FileAnalysisDisclosureVersion.Matches(settings, consent.DisclosureVersion))
        {
            throw new FileAnalysisDisclosureChangedException();
        }

        // A stale open job must not wedge the file when no worker is running (issue #444 §3 step 1), so this
        // file's expired rows are failed inline before the one-open-job check.
        await queue.SweepAsync(accountFileId: accountFile.Id, cancellationToken: cancellationToken);

        // One open job per file. Check-then-insert, so two clients posting within one round-trip can both
        // pass it — accepted (product decision): each is separately consented and recorded, and the rate
        // limiter bounds it. The client closes the double-click case by refusing a second click.
        var open = await context.FileAnalysisJobs.AsNoTracking()
            .Where(j => j.AccountFileId == accountFile.Id
                && (j.Status == ContextJobStatus.Queued || j.Status == ContextJobStatus.Running))
            .OrderByDescending(j => j.QueuedAt)
            .Select(j => (Guid?)j.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (open is { } openId)
        {
            throw new FileAnalysisInProgressException(openId);
        }

        var job = new FileAnalysisJob
        {
            AccountFileId = accountFile.Id,
            // Queued (issue #444): the worker claims it, re-checks this consent from an uncached read and
            // only then sends. StartedAt is set when the transfer starts, never here.
            Status = ContextJobStatus.Queued,
            QueuedAt = timeProvider.GetUtcNow().UtcDateTime,
            AnalyzerProvider = ContextAnalyzerProvider.Claude,
            // From the resolved target, not from options: the model is admin-editable now, so the value
            // stamped here has to be the value the request below is BUILT with, or the audit trail and
            // the transfer describe different runs.
            AnalyzerModel = Truncate(target.Model, 256),
            PromptVersion = promptTemplate.Version,
            // What the worker must hold to send (issue #444 §3 step 4): the template it would send, the
            // bytes the user consented to, and the destination's full origin (scheme, host and port).
            PromptTemplateHash = promptTemplate.Sha256,
            FileSha256 = Truncate(fileMetadata.Sha256Hash, 64),
            AnalyzerBaseUrlOrigin = Truncate(OriginOf(target.BaseUrl), 256),
            RequestedByUserId = requestedByUserId,
            ConsentRecorded = true,
            ConsentMethod = Truncate(string.IsNullOrWhiteSpace(consent.ConsentMethod) ? "Per-document checkbox" : consent.ConsentMethod, 128),
            ConsentText = Truncate(consent.ConsentText, 1024),
            // Lawful basis is admin-editable (issue #421 Wave 1) and stamped verbatim, so the audit
            // row records the basis asserted at the time of the transfer rather than whatever it is
            // now. That is the same reasoning that keeps the affirmed consent sentence persisted.
            LawfulBasis = Truncate(settings.LawfulBasis, 128),
            AutoLinkThresholdInForce = settings.AutoLinkThreshold,
            // The model output cap this run was built with (issue #434 §8). Stamped for the same
            // reason as the threshold beside it: MaxTokens bounds the model's output, so it bounds
            // extraction COMPLETENESS — without the stamp, a truncated extraction from six months ago
            // is indistinguishable from a model failure once an administrator retunes.
            MaxTokensInForce = settings.MaxTokens,
            // Transfer provenance (issue #439 §6), all three from the same snapshot as the lawful basis
            // above. The host records where the document actually went — which, with redirects disabled
            // on the outbound client, cannot diverge from where it was sent. The processor survived
            // only incidentally before, inside the composed consent sentence; the region, the fact that
            // decides whether this was a third-country transfer under GDPR Art. 44-49, survived nowhere.
            AnalyzerBaseUrlHost = Truncate(HostOf(target.BaseUrl), 256),
            ProcessorInForce = Truncate(settings.Processor, 128),
            ProcessorRegionInForce = Truncate(settings.ProcessorRegion, 128),
            // Issue #433: what this consent covers, stamped from the same snapshot. Match reads the
            // scope and compares the match-relevant version, so a later match never sends more, or
            // to a different destination, than this consent named.
            MatchVocabularyScope = FileAnalysisDisclosureVersion.CurrentScope,
            DisclosureVersionInForce = FileAnalysisDisclosureVersion.Compute(settings),
            MatchDisclosureVersionInForce =
                FileAnalysisDisclosureVersion.ComputeForMatch(settings, FileAnalysisDisclosureVersion.CurrentScope),
            ExtractionPromptAdditionInForce = Truncate(settings.ExtractionPromptAddition, 4000),
        };

        context.FileAnalysisJobs.Add(job);
        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Analysis job {JobId} queued.", job.Id);
        return new AnalyzeFileResponse(job.Id);
    }

    /// <summary>
    /// Runs a just-queued job in THIS process — only for a host with no worker (the <c>Testing</c>
    /// environment, the <c>ExchangeRateSyncJob</c> run-now precedent). The caller decides that by environment
    /// name alone, never by a setting.
    /// </summary>
    public async Task RunInlineAsync(Guid jobId, FileAnalysisExtractionRunner runner, CancellationToken cancellationToken)
    {
        if (await queue.TryClaimAsync(jobId, cancellationToken))
        {
            await runner.RunAsync(jobId, cancellationToken);
        }
    }

    /// <summary>A mapped candidate row (§3 step 6), shared with the worker's runner.</summary>
    internal static FileAnalysisCandidateTransaction ToCandidate(Guid jobId, ExtractedTransaction t, string accountCurrency) => new()
    {
        AnalysisJobId = jobId,
        TransactionDate = t.TransactionDate,
        BookingDate = t.BookingDate,
        Description = Truncate(t.Description, 1024) ?? string.Empty,
        Merchant = Truncate(t.Merchant, 512),
        CategoryHint = Truncate(t.CategoryHint, 256),
        Amount = t.Amount,
        Currency = NormalizeCurrency(t.Currency, accountCurrency),
        ExternalId = Truncate(t.ExternalId, 256),
        ReferenceNumber = Truncate(t.ReferenceNumber, 256),
        LlmConfidence = t.LlmConfidence.HasValue
            ? Math.Clamp(t.LlmConfidence.Value, 0m, 1m)
            : null,
        LlmModel = Truncate(t.LlmModel, 256),
        LlmProviderResponseId = Truncate(t.LlmProviderResponseId, 256),
        LlmRawJson = t.LlmRawJson,
        ReviewStatus = ContextReviewStatus.Pending,
    };

    public async Task<ImportResponse> ImportCandidatesAsync(
        Guid jobId,
        ImportRequest request,
        string userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureEnabledAsync(cancellationToken);

        var job = await context.FileAnalysisJobs
            .Include(j => j.AccountFile)
                .ThenInclude(af => af!.Account)
            .Include(j => j.CandidateTransactions)
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken)
            ?? throw new DomainNotFoundException($"Analysis job {jobId} not found.");

        if (job.Status != ContextJobStatus.Completed)
        {
            throw new DomainValidationException($"Job {jobId} is not in Completed state (current: {job.Status}).");
        }

        var account = job.AccountFile?.Account
            ?? throw new InvalidOperationException("Account could not be resolved from the analysis job.");

        // The same rule TransactionService applies (issue #237). Refused for the whole batch rather than
        // per candidate: it is a property of the job's account, so every row would fail identically.
        TransactionWriteRules.EnsureAccountIsOpen(account);

        var candidateMap = job.CandidateTransactions.ToDictionary(c => c.Id);

        var imported = 0;
        var failures = new List<ImportFailure>();

        // Loaded once for the batch rather than probed per candidate; the table is small reference data.
        var activeCurrencies = (await context.Currencies
                .AsNoTracking()
                .Where(c => c.Archived == null)
                .Select(c => c.CurrencyCode)
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // One lookup for every contact the batch names; an unknown id would otherwise reach the FK at
        // SaveChangesAsync and fail the whole batch as an unmapped 500.
        var requestedContactIds = request.Candidates
            .Where(r => r.ContactId is not null)
            .Select(r => r.ContactId!.Value)
            .Distinct()
            .ToList();
        var contactRefs = requestedContactIds.Count == 0
            ? new Dictionary<Guid, ContactRef>()
            : await contactLookup.ResolveRefsAsync(requestedContactIds, cancellationToken);

        foreach (var req in request.Candidates)
        {
            if (!candidateMap.TryGetValue(req.CandidateId, out var candidate))
            {
                failures.Add(new ImportFailure(req.CandidateId, "Candidate not found in this job."));
                continue;
            }

            // A candidate becomes a ledger row once. Without this a double submit or a retry of the same
            // request (or the same id twice in one body) imported it again. The status is also the
            // entity's concurrency token, so two requests racing past this check cannot both commit.
            if (candidate.ReviewStatus != ContextReviewStatus.Pending)
            {
                failures.Add(new ImportFailure(
                    req.CandidateId, $"Candidate has already been reviewed ({candidate.ReviewStatus})."));
                continue;
            }

            // Apply optional overrides
            var txDate = req.TransactionDate ?? candidate.TransactionDate;
            var description = req.Description ?? candidate.Description;
            var amount = req.Amount ?? candidate.Amount;
            var currency = req.Currency ?? candidate.Currency;

            // Validate required fields
            if (string.IsNullOrWhiteSpace(description))
            {
                failures.Add(new ImportFailure(req.CandidateId, "Description is required."));
                continue;
            }

            var normalizedCurrency = NormalizeCurrency(currency, account.CurrencyCode);
            if (!CurrencyValidationService.IsIsoFormat(normalizedCurrency))
            {
                failures.Add(new ImportFailure(req.CandidateId, $"Invalid currency code '{currency}'."));
                continue;
            }

            // Transactions.CurrencyCode is a foreign key to Currencies (issue #241): an extracted code
            // the store does not hold would otherwise fail the whole batch's save, not just this row.
            // Active-only, the same rule EnsureSupportedAndActive applies on every other write path.
            if (!activeCurrencies.Contains(normalizedCurrency))
            {
                failures.Add(new ImportFailure(req.CandidateId, $"Currency '{normalizedCurrency}' is not supported."));
                continue;
            }

            try
            {
                TransactionWriteRules.EnsureCurrencyMatchesAccount(account, normalizedCurrency);
                TransactionWriteRules.EnsureContactIsValid(contactRefs, req.ContactId);
                var tags = await TransactionWriteRules.ResolveTagsAsync(context, req.TransactionTagIds, cancellationToken);

                var transaction = new Transaction
                {
                    AccountId = account.AccountId,
                    Description = Truncate(description, 256) ?? string.Empty,
                    Amount = amount,
                    TimeStamp = DateTimeNormalization.NormalizeToUtc(txDate),
                    CurrencyCode = normalizedCurrency,
                    // Optional review overrides: contact, tags, and reference (external id).
                    ContactId = req.ContactId,
                    TransactionTags = tags,
                    ExternalId = Truncate(string.IsNullOrWhiteSpace(req.ExternalId) ? candidate.ExternalId : req.ExternalId, 64),
                    InternalId = Truncate(candidate.InternalId, 64),
                    Status = TransactionStatus.New,
                    StatusChangedAt = timeProvider.GetUtcNow().UtcDateTime,
                };

                context.Transactions.Add(transaction);

                candidate.ReviewStatus = ContextReviewStatus.Accepted;
                candidate.ReviewedAt = timeProvider.GetUtcNow().UtcDateTime;
                candidate.ReviewedByUserId = userId;

                imported++;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to import candidate {CandidateId}.", req.CandidateId);
                // A domain rule's message is written for the caller; anything else is internal detail.
                failures.Add(new ImportFailure(
                    req.CandidateId, ex is DomainException ? ex.Message : "The candidate could not be imported."));
            }
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another request reviewed one of these candidates between our read and this save. The
            // save is one statement batch in one transaction, so nothing of this request committed.
            throw new DomainConflictException(
                "One or more candidates were reviewed by another request. Reload the analysis and try again.");
        }

        return new ImportResponse(imported, failures.Count, failures);
    }

    private async Task<ExistingFileAnalysisJob> RequireJobAsync(Guid jobId, CancellationToken cancellationToken) =>
        await GetJobAsync(jobId, cancellationToken)
            ?? throw new DomainNotFoundException($"Analysis job {jobId} not found.");

    private static decimal? ClampConfidence(decimal? value) =>
        value.HasValue ? Math.Clamp(value.Value, 0m, 1m) : null;

    /// <summary>
    /// The kill switch, checked first on every file-analysis entry point (issue #439 §5.1).
    ///
    /// <para>
    /// A <strong>live, uncached</strong> read, not a member of the per-run snapshot: "I turned it off"
    /// has to mean the next request is refused, not that the next request within the snapshot's 30s TTL
    /// may still transfer a document to a third party — and that TTL's eviction is instance-local, so
    /// on a multi-instance deployment a cached read would not even bound the window to the TTL
    /// everywhere. The cost is one single-row primary-key read on paths that each already do at least
    /// one round trip and, on analyze, a multi-second provider call.
    /// </para>
    /// </summary>
    private async Task EnsureEnabledAsync(CancellationToken cancellationToken)
    {
        if (!await settingsLookup.IsEnabledAsync(cancellationToken))
        {
            throw new FileAnalysisDisabledException();
        }
    }

    /// <summary>
    /// Resolves the destination and model for one run, or refuses (issue #439 §11).
    ///
    /// <para>
    /// <strong>Structural, not conditional.</strong> This does not test <c>IsDegraded</c> — a single
    /// boolean cannot say which field degraded, so a rule phrased against it would either block all
    /// analysis on an unrelated bad row (a blank processor, say) or need an invented value-comparison
    /// heuristic that stops firing the moment an administrator deliberately sets a value back to its
    /// default. <c>Model</c> and <c>BaseUrl</c> are simply null when unusable, so
    /// <see cref="FileAnalysisTarget"/> cannot be constructed and the analysis cannot proceed.
    /// </para>
    ///
    /// <para>
    /// The scope of the refusal is exactly these two fields. A degradation in any of the other seven
    /// leaves analysis working, with its existing consequence unchanged: <c>IsDegraded</c> still makes
    /// the claim-free disclosure endpoint answer <c>503</c> rather than present a fallback as
    /// authoritative legal text.
    /// </para>
    /// </summary>
    private static FileAnalysisTarget RequireTarget(FileAnalysisSettings settings)
    {
        if (settings.Model is not { } model || settings.BaseUrl is not { } baseUrl)
        {
            throw new FileAnalysisUnavailableException();
        }

        return new FileAnalysisTarget(baseUrl, model);
    }

    /// <summary>
    /// The host of a resolved base URL, for <see cref="FileAnalysisJob.AnalyzerBaseUrlHost"/>. Host
    /// only — the stored value is already validated to carry no path, query or <c>userinfo</c>, and
    /// this keeps that true of the stamp even if that ever changes.
    /// </summary>
    internal static string? HostOf(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
            ? uri.Host
            : null;

    /// <summary>
    /// The destination's scheme, host and port (issue #444 §3 step 4.4) — what the worker compares before
    /// sending, so a port or scheme change is a refusal too. Never the path, query or <c>userinfo</c>.
    /// </summary>
    internal static string? OriginOf(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
            ? $"{uri.Scheme}://{uri.Host}:{uri.Port}"
            : null;

    private static string NormalizeCurrency(string? currency, string fallback)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            return fallback.ToUpperInvariant();
        }

        return currency.Trim().ToUpperInvariant();
    }

    internal static string? Truncate(string? value, int maxLength) =>
        value is null ? null : value.Length > maxLength ? value[..maxLength] : value;
}
