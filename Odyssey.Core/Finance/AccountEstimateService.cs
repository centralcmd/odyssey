using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance;

/// <summary>
/// Business logic for time-versioned account estimates (user-supplied values for non-transactional
/// assets such as property or vehicles). Mirrors <see cref="TermService"/>: validates the value and
/// currency, and resolves the currently-effective estimate by implicit supersession (the latest
/// <c>EffectiveFrom</c> on or before a date). Unlike terms, an estimate is always a single money amount in
/// the account currency, so there is no kind/unit/billing dimension or eligibility matrix — every account
/// type may carry estimates.
///
/// <para>
/// The whole flow is <see cref="OwnedEstimateService{TOwner, TEstimate, TNew, TExisting, TCurrent}"/>,
/// shared with <see cref="PropertyEstimateService"/> (issue #718 DU-3); this class only names the account
/// tables, keys and messages. The duplicate-date conflict and the current-as-of resolution are asked of
/// <see cref="EstimateEffectiveDating"/>, so the two estimate surfaces cannot disagree about either
/// (issue #167 §4).
/// </para>
/// </summary>
public class AccountEstimateService(OdysseyContext context, TimeProvider? timeProvider = null)
    : OwnedEstimateService<Account, AccountEstimate, NewAccountEstimate, ExistingAccountEstimate, CurrentAccountEstimate>(
        context, timeProvider)
{
    protected override DbSet<Account> Owners => Context.Accounts;

    protected override DbSet<AccountEstimate> Estimates => Context.AccountEstimates;

    protected override Expression<Func<Account, Guid>> OwnerKey => account => account.AccountId;

    protected override Expression<Func<AccountEstimate, Guid>> EstimateOwnerKey => estimate => estimate.AccountId;

    protected override Expression<Func<AccountEstimate, Guid>> EstimateKey => estimate => estimate.AccountEstimateId;

    protected override string OwnerNoun => "account";

    protected override string OwnerNotFoundMessage(Guid ownerId) => $"Account with ID {ownerId} was not found.";

    protected override string OwnerCurrency(Account owner) => owner.CurrencyCode;

    protected override AccountEstimate NewEstimate(Guid ownerId, DateTime createdAtUtc) =>
        new() { AccountId = ownerId, CreatedAtUtc = createdAtUtc };

    protected override EstimateInput Read(NewAccountEstimate source) =>
        new(source.Value, source.CurrencyCode, source.EffectiveFrom, source.Note);

    protected override void Assign(AccountEstimate estimate, EstimateInput validated)
    {
        estimate.Value = validated.Value;
        estimate.CurrencyCode = validated.CurrencyCode;
        estimate.EffectiveFrom = validated.EffectiveFrom;
        estimate.Note = validated.Note;
    }
}
