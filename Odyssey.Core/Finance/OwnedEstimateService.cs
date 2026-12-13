using System.Linq.Expressions;
using Mapster;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;

namespace Odyssey.Core.Finance;

/// <summary>
/// The owner-generic body of the time-versioned estimate services (issue #718 DU-3):
/// <see cref="AccountEstimateService"/> and <see cref="PropertyEstimateService"/> are sibling services over
/// sibling tables (<see cref="AccountEstimate"/>, <see cref="PropertyEstimate"/>) and behave identically, so
/// the history/current/create/update/delete flow and the two scalar checks — a non-negative value and a
/// currency equal to the owner's — live here once.
///
/// <para>
/// The two <b>query-shaped</b> rules — the duplicate-<c>EffectiveFrom</c> conflict and the current-as-of
/// resolution — are still asked of <see cref="EstimateEffectiveDating"/>; this class only scopes the query
/// to the owner before handing it over. A source-lint (<c>EstimateEffectiveDatingTests</c>) scans this file
/// as well as the subclasses, so neither rule can be restated here.
/// </para>
///
/// <para>
/// Everything owner-specific is <b>passed in explicitly</b> by the subclass, never inferred: the tables,
/// the key selectors, the owner's currency, the noun in the messages and the not-found message. The owner
/// always comes from the route: no request body carries an owner id, and update/delete resolve the row by
/// <c>(estimateId, ownerId)</c> together, so an estimate id belonging to another owner mutates nothing.
/// </para>
/// </summary>
/// <typeparam name="TOwner">The owning entity (<see cref="Account"/>, <see cref="Property"/>).</typeparam>
/// <typeparam name="TEstimate">The estimate entity.</typeparam>
/// <typeparam name="TNew">The create/replace payload.</typeparam>
/// <typeparam name="TExisting">The history/created response DTO.</typeparam>
/// <typeparam name="TCurrent">The current-as-of response DTO.</typeparam>
public abstract class OwnedEstimateService<TOwner, TEstimate, TNew, TExisting, TCurrent>
    : IOwnedEstimateService<TNew, TExisting, TCurrent>
    where TOwner : class
    where TEstimate : class, IEffectiveDated
    where TNew : class
    where TExisting : class
    where TCurrent : class
{
    private readonly TimeProvider timeProvider;

    protected OwnedEstimateService(OdysseyContext context, TimeProvider? timeProvider)
    {
        Context = context;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    protected OdysseyContext Context { get; }

    /// <summary>The owner table, e.g. <c>Accounts</c>.</summary>
    protected abstract DbSet<TOwner> Owners { get; }

    /// <summary>The estimate table, e.g. <c>AccountEstimates</c>.</summary>
    protected abstract DbSet<TEstimate> Estimates { get; }

    /// <summary>The owner's key, e.g. <c>a =&gt; a.AccountId</c>.</summary>
    protected abstract Expression<Func<TOwner, Guid>> OwnerKey { get; }

    /// <summary>The estimate's owner foreign key, e.g. <c>e =&gt; e.AccountId</c>.</summary>
    protected abstract Expression<Func<TEstimate, Guid>> EstimateOwnerKey { get; }

    /// <summary>The estimate's own key, e.g. <c>e =&gt; e.AccountEstimateId</c>.</summary>
    protected abstract Expression<Func<TEstimate, Guid>> EstimateKey { get; }

    /// <summary>The owner noun in messages ("account", "property").</summary>
    protected abstract string OwnerNoun { get; }

    /// <summary>The message of the <see cref="DomainNotFoundException"/> when the owner is unknown.</summary>
    protected abstract string OwnerNotFoundMessage(Guid ownerId);

    /// <summary>The owner's currency, which every estimate must be recorded in.</summary>
    protected abstract string OwnerCurrency(TOwner owner);

    /// <summary>A new, unsaved estimate row for <paramref name="ownerId"/>, stamped <paramref name="createdAtUtc"/>.</summary>
    protected abstract TEstimate NewEstimate(Guid ownerId, DateTime createdAtUtc);

    /// <summary>Reads the payload's fields.</summary>
    protected abstract EstimateInput Read(TNew source);

    /// <summary>Writes the validated, normalized fields onto the row.</summary>
    protected abstract void Assign(TEstimate estimate, EstimateInput validated);

    /// <summary>Whether the owner exists.</summary>
    public Task<bool> OwnerExists(Guid ownerId, CancellationToken cancellationToken = default) =>
        Owners.AnyAsync(OwnerKeyPredicate.Is(OwnerKey, ownerId), cancellationToken);

    /// <summary>
    /// Returns the full estimate history for an owner (newest <c>EffectiveFrom</c> first), or <c>null</c>
    /// if the owner does not exist. Optionally cut off at an as-of date.
    /// </summary>
    public async Task<IList<TExisting>?> GetHistory(
        Guid ownerId, DateTime? asOf = null, CancellationToken cancellationToken = default)
    {
        if (!await OwnerExists(ownerId, cancellationToken))
        {
            return null;
        }

        var query = Estimates.AsNoTracking().Where(OwnerKeyPredicate.Is(EstimateOwnerKey, ownerId));

        if (asOf is not null)
        {
            var cutoff = DateTimeNormalization.NormalizeToUtc(asOf.Value);
            query = query.Where(estimate => estimate.EffectiveFrom <= cutoff);
        }

        var estimates = await query.InSupersessionOrder().ToListAsync(cancellationToken);
        return estimates.Adapt<List<TExisting>>();
    }

    /// <summary>
    /// Returns the estimate in force as of <paramref name="asOf"/> (default now), or <c>null</c> when the
    /// owner has none in force — which includes an unknown owner. A caller that must tell the two apart
    /// asks <see cref="OwnerExists"/> first ("no estimate" is a <c>200</c> with a null body).
    /// </summary>
    public async Task<TCurrent?> GetCurrent(
        Guid ownerId, DateTime? asOf = null, CancellationToken cancellationToken = default)
    {
        var cutoff = DateTimeNormalization.NormalizeToUtc(asOf ?? timeProvider.GetUtcNow().UtcDateTime);

        var estimate = await EstimateEffectiveDating.ResolveCurrentAsync(
            Estimates.AsNoTracking().Where(OwnerKeyPredicate.Is(EstimateOwnerKey, ownerId)),
            cutoff,
            cancellationToken);

        return estimate?.Adapt<TCurrent>();
    }

    /// <summary>Records a new estimate on an owner.</summary>
    /// <exception cref="DomainNotFoundException">The owner does not exist.</exception>
    /// <exception cref="DomainValidationException">The value is negative, or the currency is unsupported or not the owner's.</exception>
    /// <exception cref="DomainConflictException">An estimate with the same effective date exists.</exception>
    public async Task<TExisting> Create(Guid ownerId, TNew newEstimate, CancellationToken cancellationToken = default)
    {
        var owner = await Owners.FirstOrDefaultAsync(OwnerKeyPredicate.Is(OwnerKey, ownerId), cancellationToken)
            ?? throw new DomainNotFoundException(OwnerNotFoundMessage(ownerId));

        var estimate = NewEstimate(ownerId, timeProvider.GetUtcNow().UtcDateTime);

        await ApplyAndValidate(estimate, newEstimate, ownerId, owner, excludeEstimateId: null, cancellationToken);

        Estimates.Add(estimate);
        await Context.SaveChangesAsync(cancellationToken);

        return estimate.Adapt<TExisting>();
    }

    /// <summary>
    /// Updates an estimate. Returns <c>false</c> if it is not attached to the given owner; otherwise applies
    /// the same validation as <see cref="Create"/>.
    /// </summary>
    public async Task<bool> Update(
        Guid ownerId, Guid estimateId, TNew putEstimate, CancellationToken cancellationToken = default)
    {
        var estimate = await FindOwned(ownerId, estimateId, cancellationToken);
        if (estimate is null)
        {
            return false;
        }

        var owner = await Owners.FirstOrDefaultAsync(OwnerKeyPredicate.Is(OwnerKey, ownerId), cancellationToken);
        if (owner is null)
        {
            return false;
        }

        await ApplyAndValidate(estimate, putEstimate, ownerId, owner, excludeEstimateId: estimateId, cancellationToken);

        await Context.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Deletes an estimate. Returns <c>false</c> if it is not attached to the given owner.</summary>
    public async Task<bool> Delete(Guid ownerId, Guid estimateId, CancellationToken cancellationToken = default)
    {
        var estimate = await FindOwned(ownerId, estimateId, cancellationToken);
        if (estimate is null)
        {
            return false;
        }

        Estimates.Remove(estimate);
        await Context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private Task<TEstimate?> FindOwned(Guid ownerId, Guid estimateId, CancellationToken cancellationToken) =>
        Estimates
            .Where(OwnerKeyPredicate.Is(EstimateKey, estimateId))
            .Where(OwnerKeyPredicate.Is(EstimateOwnerKey, ownerId))
            .FirstOrDefaultAsync(cancellationToken);

    private async Task ApplyAndValidate(
        TEstimate estimate, TNew payload, Guid ownerId, TOwner owner, Guid? excludeEstimateId,
        CancellationToken cancellationToken)
    {
        var source = Read(payload);
        if (source.Value < 0m)
        {
            throw new DomainValidationException("An estimated value must be greater than or equal to zero.");
        }

        // The currency defaults to the owner's and must match it when supplied — an estimate is always
        // recorded in its owner's own currency.
        var ownerCurrencyCode = OwnerCurrency(owner);
        var requested = string.IsNullOrWhiteSpace(source.CurrencyCode) ? ownerCurrencyCode : source.CurrencyCode;
        var normalized = CurrencyValidationService.Normalize(requested);
        await CurrencyValidationService.EnsureSupportedAndActive(
            Context, normalized, nameof(source.CurrencyCode), cancellationToken);

        var ownerCurrency = CurrencyValidationService.Normalize(ownerCurrencyCode);
        if (!string.Equals(normalized, ownerCurrency, StringComparison.Ordinal))
        {
            throw new DomainValidationException(
                $"An estimate must be recorded in the {OwnerNoun} currency ('{ownerCurrency}'), not '{normalized}'.");
        }

        var effectiveFrom = DateTimeNormalization.NormalizeToUtc(source.EffectiveFrom);

        var others = Estimates.Where(OwnerKeyPredicate.Is(EstimateOwnerKey, ownerId));
        if (excludeEstimateId is { } excluded)
        {
            others = others.Where(OwnerKeyPredicate.IsNot(EstimateKey, excluded));
        }

        if (await EstimateEffectiveDating.HasConflictAsync(others, effectiveFrom, cancellationToken))
        {
            throw new DomainConflictException(
                $"An estimate effective from {effectiveFrom:yyyy-MM-dd} already exists for this {OwnerNoun}.");
        }

        Assign(estimate, source with { CurrencyCode = normalized, EffectiveFrom = effectiveFrom });
    }
}

/// <summary>
/// The owner-agnostic surface of <see cref="OwnedEstimateService{TOwner, TEstimate, TNew, TExisting, TCurrent}"/>,
/// which the API's shared estimate controller base calls without naming the owner and estimate entities.
/// </summary>
public interface IOwnedEstimateService<in TNew, TExisting, TCurrent>
    where TNew : class
    where TExisting : class
    where TCurrent : class
{
    /// <summary>Whether the owner exists.</summary>
    Task<bool> OwnerExists(Guid ownerId, CancellationToken cancellationToken = default);

    /// <summary>The owner's estimate history, newest first; <c>null</c> for an unknown owner.</summary>
    Task<IList<TExisting>?> GetHistory(Guid ownerId, DateTime? asOf = null, CancellationToken cancellationToken = default);

    /// <summary>The estimate in force as of a date; <c>null</c> when none is (or the owner is unknown).</summary>
    Task<TCurrent?> GetCurrent(Guid ownerId, DateTime? asOf = null, CancellationToken cancellationToken = default);

    /// <summary>Records a new estimate on an owner.</summary>
    Task<TExisting> Create(Guid ownerId, TNew newEstimate, CancellationToken cancellationToken = default);

    /// <summary>Updates an estimate; <c>false</c> if it is not attached to the owner.</summary>
    Task<bool> Update(Guid ownerId, Guid estimateId, TNew putEstimate, CancellationToken cancellationToken = default);

    /// <summary>Deletes an estimate; <c>false</c> if it is not attached to the owner.</summary>
    Task<bool> Delete(Guid ownerId, Guid estimateId, CancellationToken cancellationToken = default);
}

/// <summary>The fields an estimate payload carries, read by <see cref="OwnedEstimateService{TOwner, TEstimate, TNew, TExisting, TCurrent}"/>.</summary>
public readonly record struct EstimateInput(decimal Value, string? CurrencyCode, DateTime EffectiveFrom, string? Note);
