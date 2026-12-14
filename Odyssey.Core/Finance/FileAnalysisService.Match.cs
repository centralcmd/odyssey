using Odyssey.Dtos;
using Odyssey.Context;
using Odyssey.Dtos.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Logging;
using ContextJobStatus = Odyssey.Context.FileAnalysisJobStatus;
using ContextAnalyzerProvider = Odyssey.Context.AnalyzerProvider;
using ContextMatchStatus = Odyssey.Context.FileAnalysisMatchStatus;
using ContextMatchMethod = Odyssey.Context.MatchMethod;
using DtoReviewStatus = Odyssey.Dtos.Finance.CandidateTransactionReviewStatus;
using DtoMatchStatus = Odyssey.Dtos.Finance.FileAnalysisMatchStatus;
using DtoMatchMethod = Odyssey.Dtos.Finance.MatchMethod;
using Context = Odyssey.Context;

namespace Odyssey.Core.Finance;

public partial class FileAnalysisService
{
    /// <summary>
    /// The text of the match prompt a names-only run sends, unchanged from before issue #433; stamped as
    /// <see cref="FileAnalysisJob.MatchPromptVersion"/> on such a run.
    /// </summary>
    private const string LegacyMatchPromptVersion = "1.0";

    /// <summary>
    /// The default payload budget, in characters of serialised vocabulary JSON (issue #433 §10): about
    /// 50 000 tokens for Latin text (an estimate, not measured). Over it, aliases are dropped for the run,
    /// then descriptions; names are always sent. Not a count cap and never a reason to skip matching.
    /// </summary>
    public const int DefaultMatchVocabularyBudget = 200_000;

    /// <summary>The payload budget in force. Settable so a test can reach the reduction stages cheaply.</summary>
    public int MatchVocabularyBudget { get; init; } = DefaultMatchVocabularyBudget;

    private static readonly System.Text.Json.JsonSerializerOptions BudgetJsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// The AI <em>match</em> step (issue #266): resolve each extracted candidate's free-text
    /// merchant/category to existing contacts/tags via a second LLM call, then persist the resolved
    /// ids/confidences. Since issue #433 the vocabulary carries contact aliases and tag descriptions
    /// when the job's consent covers them, every active contact and tag is sent (no count cap), and the
    /// administrator's match guidance is added. Runs only on an extraction-completed job; a provider
    /// failure is recorded on <see cref="FileAnalysisJob.MatchStatus"/> and never blocks importing.
    /// </summary>
    public async Task<ExistingFileAnalysisJob> MatchAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        await EnsureEnabledAsync(cancellationToken);

        // One snapshot for the whole match run, used for the destination check AND for everything sent,
        // so the check and the transfer cannot describe different moments (issue #433 §3 step 2).
        var matchSettings = await settingsLookup.GetAsync(cancellationToken);

        // A failed read cannot verify the job's consent: refuse (503) rather than guess.
        if (matchSettings.ReadFailed)
        {
            throw new FileAnalysisUnavailableException();
        }

        // Same refusal as the analyze path: an unusable model or destination stops the run rather than
        // quietly falling back to the shipped defaults. The match call is a transfer too.
        var matchTarget = RequireTarget(matchSettings);

        var job = await BeginMatchAsync(jobId, matchSettings, matchTarget, cancellationToken);

        var providerCalled = false;
        try
        {
            job.AutoLinkThresholdInForce = matchSettings.AutoLinkThreshold;
            job.MaxTokensInForce = matchSettings.MaxTokens;
            job.MatchTimeoutSecondsInForce = matchSettings.MatchTimeoutSeconds;

            var scope = job.MatchVocabularyScope ?? FileAnalysisMatchVocabularyScope.NamesOnly;
            var extended = scope == FileAnalysisMatchVocabularyScope.NamesAliasesDescriptions;

            var vocabulary = await BuildVocabularyAsync(extended, cancellationToken);

            // Stamps BEFORE the provider call, in a second save after the claim (issue #433 §3 step 6):
            // a failed or timed-out match still records what was sent.
            job.VocabularyCount = vocabulary.TotalCount;
            job.ContactCount = vocabulary.Contacts.Count;
            job.TagCount = vocabulary.Tags.Count;
            job.AliasCount = vocabulary.Contacts.Sum(c => c.Aliases?.Count ?? 0);
            job.TagDescriptionCount = vocabulary.Tags.Count(t => t.Description is not null);
            job.VocabularyReduction = vocabulary.Reduction;
            job.MatchPromptAdditionInForce = extended ? Truncate(matchSettings.MatchPromptAddition, 4000) : null;
            job.MatchPromptVersion = extended ? Truncate(promptTemplate.Version, 32) : LegacyMatchPromptVersion;
            await context.SaveChangesAsync(cancellationToken);

            var candidates = job.CandidateTransactions.ToList();
            var inputs = candidates
                .Select((c, index) => new MatchCandidateInput(index, c.Merchant, c.CategoryHint))
                .ToList();

            var prompt = extended
                ? new MatchPromptOptions(true, matchSettings.MatchPromptAddition)
                : MatchPromptOptions.Legacy;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(matchSettings.MatchTimeoutSeconds));

            providerCalled = true;
            var results = await provider.MatchTransactionsAsync(
                inputs, vocabulary.Contacts, vocabulary.Tags, matchTarget, matchSettings.MaxTokens, prompt,
                timeoutCts.Token);

            ApplyMatches(candidates, results, vocabulary, matchSettings.AutoLinkThreshold);

            job.MatchStatus = ContextMatchStatus.Completed;
            job.MatchGeneration++;
            await SaveMatchesAsync(cancellationToken);

            logger.LogInformation("Match for job {JobId} completed over {Vocab} names.", jobId, job.VocabularyCount);
        }
        catch (Exception ex)
        {
            // Every failure after the claim ends the run as Failed — including the caller disconnecting,
            // which used to escape this handler and leave the job Running for good (issue #433). Saved
            // with CancellationToken.None for exactly that case. The reason is CURATED, never the raw
            // provider body: it is surfaced in the review dialog.
            var callerCancelled = ex is OperationCanceledException && cancellationToken.IsCancellationRequested;
            logger.LogError(ex, "Match for job {JobId} failed.", jobId);

            job.MatchStatus = ContextMatchStatus.Failed;
            job.MatchGeneration++;
            job.MatchFailureMessage = !providerCalled
                ? "Matching could not start."
                : ex is FileAnalysisCredentialException
                    ? "The matching provider credential is missing or unreadable on this server."
                    : "The matching provider returned an error.";
            await SaveFailedMatchAsync(job);

            if (callerCancelled)
            {
                throw;
            }
        }

        return await RequireJobAsync(jobId, cancellationToken);
    }

    /// <summary>
    /// Records a failed match even when the request was cancelled. Pending candidate changes from a
    /// half-applied run are discarded first, so only the job's status is written.
    /// </summary>
    private async Task SaveFailedMatchAsync(FileAnalysisJob job)
    {
        foreach (var entry in context.ChangeTracker.Entries()
                     .Where(e => e.Entity is not FileAnalysisJob && e.State != EntityState.Unchanged)
                     .ToList())
        {
            entry.State = entry.State == EntityState.Added ? EntityState.Detached : EntityState.Unchanged;
        }

        try
        {
            await context.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException saveEx)
        {
            // Nothing more can be done for this run; the original failure is what the caller sees.
            logger.LogError(saveEx, "Recording the failed match for job {JobId} failed.", job.Id);
        }
    }

    /// <summary>
    /// Loads the job, checks that the destination and disclosure still match its consent, and claims it
    /// for matching. The precondition failures here are HTTP errors (<c>409</c>), and nothing has been
    /// sent when one is raised; a provider failure later is not — that sets <c>MatchStatus</c> and still
    /// returns the job so Review opens with the raw candidates.
    ///
    /// <para>
    /// The claim is the first write, and it is guarded twice: the running check, and the
    /// <see cref="FileAnalysisJob.MatchGeneration"/> concurrency token. The check alone is
    /// check-then-save, so two simultaneous requests could both pass it; the token makes the second
    /// save fail, and that failure is the same <c>409</c> "already running" (issue #433 §3 step 6).
    /// </para>
    /// </summary>
    private async Task<FileAnalysisJob> BeginMatchAsync(
        Guid jobId, FileAnalysisSettings settings, FileAnalysisTarget target, CancellationToken cancellationToken)
    {
        var job = await context.FileAnalysisJobs
            .Include(j => j.CandidateTransactions)
                .ThenInclude(c => c.MatchedTags)
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken)
            ?? throw new DomainNotFoundException($"Analysis job {jobId} not found.");

        if (job.Status != ContextJobStatus.Completed)
        {
            throw new DomainConflictException($"Job {jobId} extraction is not Completed (current: {job.Status}).");
        }

        if (job.MatchStatus == ContextMatchStatus.Running)
        {
            throw new DomainConflictException($"A match for job {jobId} is already running.");
        }

        EnsureDestinationUnchanged(job, settings, target);

        job.MatchStatus = ContextMatchStatus.Running;
        job.MatchFailureMessage = null;
        job.MatchGeneration++;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainConflictException($"A match for job {jobId} is already running.");
        }

        return job;
    }

    /// <summary>
    /// Refuses a match whose destination or match disclosure differs from the one the job was consented
    /// under (issue #433 §3 step 2). Legacy stamps that are <c>NULL</c> skip their part of the check,
    /// which is the pre-feature behaviour. The extraction-guidance flag is not part of the match version:
    /// extraction already ran, so toggling that guidance must not refuse open analyses.
    /// </summary>
    private static void EnsureDestinationUnchanged(
        FileAnalysisJob job, FileAnalysisSettings settings, FileAnalysisTarget target)
    {
        var changed =
            (job.AnalyzerBaseUrlHost is { } host
                && !string.Equals(host, Truncate(HostOf(target.BaseUrl), 256), StringComparison.OrdinalIgnoreCase))
            || (job.ProcessorInForce is { } processor
                && !string.Equals(processor, Truncate(settings.Processor, 128), StringComparison.Ordinal))
            || (job.ProcessorRegionInForce is { } region
                && !string.Equals(region, Truncate(settings.ProcessorRegion, 128), StringComparison.Ordinal))
            || (job.MatchDisclosureVersionInForce is { } version
                && !string.Equals(
                    version,
                    FileAnalysisDisclosureVersion.ComputeForMatch(
                        settings, job.MatchVocabularyScope ?? FileAnalysisMatchVocabularyScope.NamesOnly),
                    StringComparison.Ordinal));

        if (changed)
        {
            throw new FileAnalysisDestinationChangedException();
        }
    }

    /// <summary>
    /// What the provider is allowed to see, and how to read its answer back. Names are token-mapped both
    /// ways: the entries carry opaque refs plus names, and the maps turn a returned ref back into an id —
    /// which is also the set-membership check that drops any ref the model invented. An alias is never a
    /// ref: a match on one is answered with its contact's ref.
    /// </summary>
    private sealed record MatchVocabulary(
        IReadOnlyList<VocabularyEntry> Contacts,
        IReadOnlyDictionary<string, Guid> ContactIdByRef,
        IReadOnlyList<VocabularyEntry> Tags,
        IReadOnlyDictionary<string, Guid> TagIdByRef,
        FileAnalysisVocabularyReduction Reduction)
    {
        public int TotalCount => Contacts.Count + Tags.Count;
    }

    /// <summary>
    /// Builds the vocabulary: every non-archived contact and tag, each assigned an opaque short ref
    /// token. With <paramref name="extended"/> (the job's consent covers it, issue #433) a contact carries
    /// its alias values and a tag its description; never alias labels, notes or organisation numbers.
    ///
    /// <para>
    /// There is no count cap. The only bound is the payload budget, applied in stages: over it, aliases
    /// are dropped; still over, descriptions are dropped. Names are always sent, and matching always runs.
    /// </para>
    /// </summary>
    private async Task<MatchVocabulary> BuildVocabularyAsync(bool extended, CancellationToken cancellationToken)
    {
        IReadOnlyList<ContactMatchRef> contacts = extended
            ? await contactLookup.ListActiveContactMatchRefsAsync(cancellationToken)
            : (await contactLookup.ListActiveContactRefsAsync(cancellationToken))
                .Select(c => new ContactMatchRef(c.ContactId, c.Name, []))
                .ToList();

        var tags = await context.TransactionTags
            .Where(t => t.Archived == null)
            .Select(t => new { t.TransactionTagId, t.Name, t.Description })
            .ToListAsync(cancellationToken);

        var contactIdByRef = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var fullContacts = new List<VocabularyEntry>(contacts.Count);
        for (var i = 0; i < contacts.Count; i++)
        {
            var token = $"c{i}";
            fullContacts.Add(new VocabularyEntry(
                token, contacts[i].Name, extended && contacts[i].Aliases.Count > 0 ? contacts[i].Aliases : null));
            contactIdByRef[token] = contacts[i].ContactId;
        }

        var tagIdByRef = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var fullTags = new List<VocabularyEntry>(tags.Count);
        for (var i = 0; i < tags.Count; i++)
        {
            var token = $"t{i}";
            fullTags.Add(new VocabularyEntry(
                token, tags[i].Name,
                Description: extended && !string.IsNullOrWhiteSpace(tags[i].Description) ? tags[i].Description : null));
            tagIdByRef[token] = tags[i].TransactionTagId;
        }

        var reduction = FileAnalysisVocabularyReduction.None;
        IReadOnlyList<VocabularyEntry> sentContacts = fullContacts;
        IReadOnlyList<VocabularyEntry> sentTags = fullTags;

        if (extended && Measure(sentContacts, sentTags) > MatchVocabularyBudget)
        {
            sentContacts = fullContacts.Select(c => c with { Aliases = null }).ToList();
            reduction = FileAnalysisVocabularyReduction.AliasesOmitted;

            if (Measure(sentContacts, sentTags) > MatchVocabularyBudget)
            {
                sentTags = fullTags.Select(t => t with { Description = null }).ToList();
                reduction = FileAnalysisVocabularyReduction.AliasesAndDescriptionsOmitted;
            }
        }

        return new MatchVocabulary(sentContacts, contactIdByRef, sentTags, tagIdByRef, reduction);
    }

    /// <summary>The serialised size of a vocabulary, in characters, for the payload budget.</summary>
    private static int Measure(IReadOnlyList<VocabularyEntry> contacts, IReadOnlyList<VocabularyEntry> tags) =>
        System.Text.Json.JsonSerializer.Serialize(new { contacts, tags }, BudgetJsonOptions).Length;

    /// <summary>
    /// Writes the provider's answer onto the candidate rows. The server owns the auto-link policy: a field
    /// whose confidence reaches the threshold is auto-applied (MatchMethod = Llm); a sub-threshold match is
    /// still persisted (id + confidence) as a suggestion but leaves the row MatchMethod = None — so the
    /// stored data, not a client constant, distinguishes auto-linked from suggested for every consumer.
    /// </summary>
    private void ApplyMatches(
        List<FileAnalysisCandidateTransaction> candidates,
        IReadOnlyList<MatchedCandidate> results,
        MatchVocabulary vocabulary,
        decimal threshold)
    {
        // Last write per index wins, in case the model emits a duplicate index.
        var byIndex = results
            .GroupBy(r => r.Index)
            .ToDictionary(g => g.Key, g => g.Last());

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];

            // Idempotency: a re-run never clobbers a reviewer-curated row — only None/Llm rows are
            // refreshed with fresh suggestions.
            if (candidate.MatchMethod == ContextMatchMethod.Manual)
            {
                continue;
            }

            ClearPriorSuggestions(candidate);

            if (!byIndex.TryGetValue(i, out var match))
            {
                continue;
            }

            // Whether any field reached the auto-link threshold — drives the row's MatchMethod.
            var autoApplied = false;

            // Set-membership validation: a ref the model invents (not in the sent list) is dropped.
            if (match.ContactRef is { } contactRef && vocabulary.ContactIdByRef.TryGetValue(contactRef, out var contactId))
            {
                var confidence = ClampConfidence(match.ContactConfidence);
                candidate.MatchedContactId = contactId;
                candidate.MerchantMatchConfidence = confidence;
                if (confidence >= threshold)
                {
                    autoApplied = true;
                }
            }

            var tagIds = match.TagRefs
                .Select(r => vocabulary.TagIdByRef.TryGetValue(r, out var id) ? (Guid?)id : null)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();
            if (tagIds.Count > 0)
            {
                foreach (var tagId in tagIds)
                {
                    candidate.MatchedTags.Add(new FileAnalysisCandidateTag
                    {
                        CandidateTransactionId = candidate.Id,
                        TransactionTagId = tagId,
                    });
                }

                var confidence = ClampConfidence(match.CategoryConfidence);
                candidate.CategoryMatchConfidence = confidence;
                if (confidence >= threshold)
                {
                    autoApplied = true;
                }
            }

            // Llm = at least one field was auto-applied (≥ threshold); a row carrying only
            // sub-threshold suggestions stays None (the ids are suggestions, not applied values).
            candidate.MatchMethod = autoApplied ? ContextMatchMethod.Llm : ContextMatchMethod.None;
        }
    }

    // Replace prior suggestions transactionally (delete-then-insert in the caller's one SaveChanges).
    private void ClearPriorSuggestions(FileAnalysisCandidateTransaction candidate)
    {
        if (candidate.MatchedTags.Count > 0)
        {
            context.FileAnalysisCandidateTags.RemoveRange(candidate.MatchedTags);
        }

        candidate.MatchedTags.Clear();
        candidate.MatchedContactId = null;
        candidate.MerchantMatchConfidence = null;
        candidate.CategoryMatchConfidence = null;
        candidate.MatchMethod = ContextMatchMethod.None;
    }

    /// <summary>
    /// Saves a match run, yielding to an import that reviewed some of its candidates while the provider
    /// call was in flight: their review wins, they are restored as stored, and the rest is saved.
    ///
    /// <para>
    /// Two layers, because <c>ReviewStatus</c> is a concurrency token (issue #237). The re-read just
    /// before saving catches the ordinary case — a provider call takes seconds — on every provider.
    /// The catch covers the window between that read and the save; it relies on the failed save having
    /// rolled back, which holds on MariaDB (<c>FileAnalysisImportConcurrencyTests</c>) but not on the
    /// InMemory provider, which has no transactions and applies a failed batch partially.
    /// </para>
    /// </summary>
    private async Task SaveMatchesAsync(CancellationToken cancellationToken)
    {
        var candidates = context.ChangeTracker.Entries<FileAnalysisCandidateTransaction>().ToList();
        var ids = candidates.Select(e => e.Entity.Id).ToList();
        var storedStatuses = await context.FileAnalysisCandidateTransactions
            .AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.ReviewStatus })
            .ToDictionaryAsync(c => c.Id, c => c.ReviewStatus, cancellationToken);

        foreach (var entry in candidates.Where(e =>
                     storedStatuses.TryGetValue(e.Entity.Id, out var stored)
                     && stored != e.Property(c => c.ReviewStatus).OriginalValue))
        {
            await RestoreAsStoredAsync(entry, cancellationToken);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            foreach (var entry in ex.Entries)
            {
                if (entry.Entity is FileAnalysisCandidateTransaction candidate)
                {
                    await RestoreAsStoredAsync(context.Entry(candidate), cancellationToken);
                }
                else
                {
                    await entry.ReloadAsync(cancellationToken);
                }
            }

            await context.SaveChangesAsync(cancellationToken);
        }
    }

    // A reload restores the candidate's own columns only; its tag links are separate rows, so the
    // links this run added are dropped and the ones it removed are kept, leaving them as stored.
    private async Task RestoreAsStoredAsync(
        EntityEntry<FileAnalysisCandidateTransaction> entry,
        CancellationToken cancellationToken)
    {
        var candidate = entry.Entity;
        var links = context.ChangeTracker.Entries<FileAnalysisCandidateTag>()
            .Where(e => e.Entity.CandidateTransactionId == candidate.Id)
            .ToList();
        var stored = links.Where(e => e.State != EntityState.Added).Select(e => e.Entity).ToList();

        foreach (var link in links)
        {
            link.State = link.State == EntityState.Added ? EntityState.Detached : EntityState.Unchanged;
        }

        candidate.MatchedTags.Clear();
        foreach (var tag in stored)
        {
            candidate.MatchedTags.Add(tag);
        }

        await entry.ReloadAsync(cancellationToken);
    }
}
