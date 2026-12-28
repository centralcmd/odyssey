using Odyssey.Core;
using Odyssey.Context;
using Odyssey.Dtos.Finance;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;
using Mapster;
using Microsoft.EntityFrameworkCore;
using Context = Odyssey.Context;

namespace Odyssey.Core.Finance;

public class TransactionService
{
    private readonly OdysseyContext context;
    private readonly IContactLookup contactLookup;
    private readonly TimeProvider timeProvider;

    public TransactionService(OdysseyContext context, IContactLookup contactLookup, TimeProvider? timeProvider = null)
    {
        this.context = context;
        this.contactLookup = contactLookup;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Server-side paged list (issue #277): search + account/status/tag/direction/date filters + allowlisted sort.</summary>
    public async Task<PagedResult<ExistingTransaction>> ListAsync(
        TransactionsQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var q = context.Transactions.AsQueryable();

        if (query.AccountIds is { Length: > 0 } accountIds)
        {
            q = q.Where(t => accountIds.Contains(t.AccountId));
        }

        if (query.Statuses is { Length: > 0 } statuses)
        {
            q = q.Where(t => statuses.Contains(t.Status));
        }

        if (query.TagIds is { Length: > 0 } tagIds)
        {
            q = q.Where(t => t.TransactionTags.Any(tag => tagIds.Contains(tag.TransactionTagId)));
        }

        // The merchant filter. A transaction with no contact matches no value, so it drops out of a
        // filtered list rather than surviving as an "unassigned" bucket the picker cannot express.
        if (query.ContactIds is { Length: > 0 } contactIds)
        {
            q = q.Where(t => t.ContactId != null && contactIds.Contains(t.ContactId.Value));
        }

        q = query.Direction switch
        {
            TransactionDirection.Income => q.Where(t => t.Amount >= 0),
            TransactionDirection.Expense => q.Where(t => t.Amount < 0),
            _ => q,
        };

        if (query.From is { } from)
        {
            q = q.Where(t => t.TimeStamp >= from);
        }
        if (query.To is { } to)
        {
            q = q.Where(t => t.TimeStamp <= to);
        }

        return await ListFilteredAsync(
            q, query.Search, query.SortBy, query.SortDir, query.Offset, query.Limit, cancellationToken);
    }

    /// <summary>
    /// The transaction list pipeline shared by every paged transaction read (issue #226 §3.1): search,
    /// allowlisted sort, paging, the <c>Include</c> shape, the projection and the contact enrichment,
    /// over a query the caller has already scoped. There is ONE projection, so a second endpoint built
    /// on this cannot drift from <c>GET /api/transactions</c> in shape, search semantics or ordering.
    /// </summary>
    internal async Task<PagedResult<ExistingTransaction>> ListFilteredAsync(
        IQueryable<Transaction> filtered,
        string? search,
        TransactionSortBy? sortBy,
        SortDirection? sortDir,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var q = filtered
            .AsNoTracking()
            .Include(transaction => transaction.Account)
            .Include(transaction => transaction.TransactionTags)
            .Include(transaction => transaction.TransactionFiles)
            .ThenInclude(tf => tf.FileMetadata)
            .AsSplitQuery()
            .AsQueryable();

        var term = ListQuery.NormalizeSearch(search);
        if (term is not null)
        {
            var pattern = ListQuery.ContainsPattern(term);
            var contactMatchIds = (await contactLookup.SearchIdsByNameAsync(term, cancellationToken)).ToHashSet();
            q = q.Where(t =>
                EF.Functions.Like(t.Description, pattern) ||
                (t.Account != null && EF.Functions.Like(t.Account.Name, pattern)) ||
                (t.ContactId != null && contactMatchIds.Contains(t.ContactId.Value)) ||
                t.TransactionTags.Any(tag => EF.Functions.Like(tag.Name, pattern)));
        }

        var ascending = ListQuery.Ascending(sortDir, naturalDefaultAscending: sortBy is TransactionSortBy.Desc or TransactionSortBy.Contact or TransactionSortBy.Account or TransactionSortBy.Status);
        IOrderedQueryable<Transaction> sorted = sortBy switch
        {
            TransactionSortBy.Amount => ascending ? q.OrderBy(t => t.Amount) : q.OrderByDescending(t => t.Amount),
            TransactionSortBy.Desc => ascending ? q.OrderBy(t => t.Description) : q.OrderByDescending(t => t.Description),
            // NOTE: contact-name sort is id-order. A name sort is expressible in SQL with the single
            // context, but switching to it changes result ordering, so it belongs to its own change.
            // Nulls-last is preserved.
            TransactionSortBy.Contact => ascending
                ? q.OrderBy(t => t.ContactId == null).ThenBy(t => t.ContactId)
                : q.OrderBy(t => t.ContactId == null).ThenByDescending(t => t.ContactId),
            TransactionSortBy.Account => ascending
                ? q.OrderBy(t => t.Account!.Name) : q.OrderByDescending(t => t.Account!.Name),
            TransactionSortBy.Status => ascending ? q.OrderBy(t => t.Status) : q.OrderByDescending(t => t.Status),
            _ => ascending ? q.OrderBy(t => t.TimeStamp) : q.OrderByDescending(t => t.TimeStamp),
        };
        q = sorted.ThenBy(t => t.TransactionId);

        var result = await q.ToPagedResultAsync(offset, limit, t => t.Adapt<ExistingTransaction>(), cancellationToken);
        await EnrichContactsAsync(result.Items, cancellationToken);
        return result;
    }

    /// <summary>
    /// Summary rollup for the page header (issue #372): status buckets, direction buckets and the
    /// money in/out totals, aggregated in SQL. Unfiltered by design — the header reflects the whole
    /// ledger while the grid stays paged, which is the point of not fetching every row to count them.
    /// Only the status buckets include scheduled and overdue rows (issue #776 §5.4).
    /// </summary>
    public async Task<TransactionSummary> GetSummary(CancellationToken cancellationToken = default)
    {
        var byStatus = await context.Transactions
            .AsNoTracking()
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        // Grouping on the sign keeps this to a single GROUP BY that every provider translates,
        // rather than conditional SUMs over the whole table.
        var byDirection = await context.Transactions
            .AsNoTracking()
            .WherePosted()
            .GroupBy(t => t.Amount >= 0)
            .Select(g => new { IsIncome = g.Key, Count = g.Count(), Total = g.Sum(t => t.Amount) })
            .ToListAsync(cancellationToken);

        var counts = new TransactionStatusCounts();
        foreach (var row in byStatus)
        {
            switch (row.Status)
            {
                case TransactionStatus.New:
                    counts.New += row.Count;
                    break;
                case TransactionStatus.Approved:
                    counts.Approved += row.Count;
                    break;
                case TransactionStatus.Flagged:
                    counts.Flagged += row.Count;
                    break;
                case TransactionStatus.Scheduled:
                    counts.Scheduled += row.Count;
                    break;
                case TransactionStatus.Overdue:
                    counts.Overdue += row.Count;
                    break;
            }
        }

        var income = byDirection.FirstOrDefault(r => r.IsIncome);
        var expense = byDirection.FirstOrDefault(r => !r.IsIncome);

        return new TransactionSummary
        {
            TotalTransactions = byStatus.Where(r => TransactionStatusRules.IsPosted(r.Status)).Sum(r => r.Count),
            CountsByStatus = counts,
            IncomeCount = income?.Count ?? 0,
            ExpenseCount = expense?.Count ?? 0,
            TotalIn = income?.Total ?? 0m,
            TotalOut = Math.Abs(expense?.Total ?? 0m),
        };
    }

    // Transaction carries no Contact navigation, so Mapster cannot populate ExistingTransaction.Contact
    // from the entity graph. Resolve the full contacts through IContactLookup by id and attach them to
    // the projected DTOs.
    private async Task EnrichContactsAsync(IReadOnlyCollection<ExistingTransaction> transactions, CancellationToken cancellationToken)
    {
        var contactIds = transactions
            .Where(t => t.ContactId is not null)
            .Select(t => t.ContactId!.Value)
            .Distinct()
            .ToList();

        if (contactIds.Count == 0)
        {
            return;
        }

        var contacts = await contactLookup.ResolveContactsAsync(contactIds, cancellationToken);
        foreach (var transaction in transactions)
        {
            if (transaction.ContactId is { } contactId)
            {
                transaction.Contact = contacts.GetValueOrDefault(contactId);
            }
        }
    }

    /// <summary>
    /// Whether the transaction exists, without loading its tags, files and contact (issue #287 M9).
    /// </summary>
    public async Task<bool> Exists(Guid transactionId, CancellationToken cancellationToken = default) =>
        await context.Transactions.AnyAsync(t => t.TransactionId == transactionId, cancellationToken);

    public async Task<ExistingTransaction?> Get(Guid transactionId, CancellationToken cancellationToken = default)
    {
        var transaction = await context.Transactions
            .AsNoTracking()
            .Include(t => t.Account)
            .Include(t => t.TransactionTags)
            .Include(t => t.TransactionFiles)
            .ThenInclude(tf => tf.FileMetadata)
            .AsSplitQuery()
            .FirstOrDefaultAsync(l => l.TransactionId == transactionId, cancellationToken);
        var dto = transaction.Adapt<ExistingTransaction>();
        if (dto is not null)
        {
            await EnrichContactsAsync([dto], cancellationToken);
        }
        return dto;
    }

    public async Task<ExistingTransaction> Create(NewTransaction newTransaction, CancellationToken cancellationToken = default)
    {
        EnsureStatusIsPosted(newTransaction.Status);

        var normalizedCurrencyCode = CurrencyValidationService.Normalize(newTransaction.CurrencyCode);
        await CurrencyValidationService.EnsureSupportedAndActive(context, normalizedCurrencyCode, nameof(newTransaction.CurrencyCode));
        await EnsureAccountIsValid(newTransaction.AccountId, normalizedCurrencyCode, cancellationToken);

        var tags = await ResolveTags(newTransaction.TransactionTagIds, cancellationToken);

        var transaction = new Transaction
        {
            Description = newTransaction.Description,
            TimeStamp = newTransaction.TimeStamp is { } timeStamp
                ? DateTimeNormalization.NormalizeToUtc(timeStamp)
                : timeProvider.GetUtcNow().UtcDateTime,
            Amount = newTransaction.Amount,
            AccountId = newTransaction.AccountId,
            ContactId = newTransaction.ContactId,
            ExternalId = newTransaction.ExternalId,
            InternalId = newTransaction.InternalId,
            ExtraData = newTransaction.ExtraData,
            Status = newTransaction.Status,
            StatusComment = newTransaction.StatusComment,
            StatusChangedAt = timeProvider.GetUtcNow().UtcDateTime,
            CurrencyCode = normalizedCurrencyCode,
            TransactionTags = tags,
        };

        await EnsureContactIsValid(newTransaction.ContactId, cancellationToken);

        context.Transactions.Add(transaction);
        await context.SaveChangesAsync(cancellationToken);

        return (await Get(transaction.TransactionId, cancellationToken))!;
    }

    public async Task<ExistingTransaction?> Update(Guid id, NewTransaction putTransaction, CancellationToken cancellationToken = default)
    {
        var transaction = await context.Transactions
            .Include(e => e.TransactionTags)
            .FirstOrDefaultAsync(e => e.TransactionId == id, cancellationToken);
        if (transaction is null)
        {
            return null;
        }

        // An unpaid row accepts either unpaid status: the worker may have turned it Overdue while the form was open.
        if (!TransactionStatusRules.IsUnpaid(transaction.Status))
        {
            EnsureStatusIsPosted(putTransaction.Status);
        }

        var normalizedCurrencyCode = CurrencyValidationService.Normalize(putTransaction.CurrencyCode);
        await CurrencyValidationService.EnsureSupportedAndActive(context, normalizedCurrencyCode, nameof(putTransaction.CurrencyCode));

        transaction.Description = putTransaction.Description;
        transaction.Amount = putTransaction.Amount;
        // TimeStamp is nullable only so create can default it; an omitted value on update keeps the
        // stored date rather than moving the transaction to now (issue #242).
        if (putTransaction.TimeStamp is { } timeStamp)
        {
            transaction.TimeStamp = DateTimeNormalization.NormalizeToUtc(timeStamp);
        }
        transaction.AccountId = putTransaction.AccountId;
        transaction.CurrencyCode = normalizedCurrencyCode;
        await EnsureAccountIsValid(putTransaction.AccountId, normalizedCurrencyCode, cancellationToken);
        await EnsureContactIsValid(putTransaction.ContactId, cancellationToken);

        await ReconcileTags(transaction, putTransaction.TransactionTagIds, cancellationToken);
        transaction.ContactId = putTransaction.ContactId;
        transaction.ExternalId = putTransaction.ExternalId;
        transaction.InternalId = putTransaction.InternalId;
        transaction.ExtraData = putTransaction.ExtraData;

        // Which of the two unpaid statuses the row has follows its saved date, never the request.
        var status = TransactionStatusRules.IsUnpaid(putTransaction.Status)
            ? TransactionStatusRules.UnpaidStatusFor(transaction.TimeStamp, timeProvider.GetUtcNow().UtcDateTime.Date)
            : putTransaction.Status;
        var statusChanged = transaction.Status != status;
        transaction.Status = status;
        transaction.StatusComment = putTransaction.StatusComment;

        if (statusChanged)
        {
            transaction.StatusChangedAt = timeProvider.GetUtcNow().UtcDateTime;
        }

        await SaveOrConflictAsync(cancellationToken);

        return (await Get(transaction.TransactionId, cancellationToken))!;
    }

    private async Task EnsureAccountIsValid(Guid accountId, string transactionCurrencyCode, CancellationToken cancellationToken = default)
    {
        var account = await context.Accounts.FirstOrDefaultAsync(a => a.AccountId == accountId, cancellationToken);
        if (account is null)
        {
            throw new DomainValidationException($"Account ID {accountId} was not found.");
        }

        TransactionWriteRules.EnsureAccountIsOpen(account);
        TransactionWriteRules.EnsureCurrencyMatchesAccount(account, transactionCurrencyCode);
    }

    private Task<List<TransactionTag>> ResolveTags(IEnumerable<Guid>? tagIds, CancellationToken cancellationToken = default) =>
        TransactionWriteRules.ResolveTagsAsync(context, tagIds, cancellationToken);

    // Diff the requested tag set against the transaction's current tags, inserting missing links and
    // removing dropped ones (rather than delete-all-then-reinsert, which churns the join rows).
    private async Task ReconcileTags(Transaction transaction, IEnumerable<Guid>? tagIds, CancellationToken cancellationToken = default)
    {
        var desiredTags = await ResolveTags(tagIds, cancellationToken);
        var desiredIds = desiredTags.Select(tag => tag.TransactionTagId).ToHashSet();
        var currentIds = transaction.TransactionTags.Select(tag => tag.TransactionTagId).ToHashSet();

        foreach (var removed in transaction.TransactionTags.Where(tag => !desiredIds.Contains(tag.TransactionTagId)).ToList())
        {
            transaction.TransactionTags.Remove(removed);
        }

        foreach (var added in desiredTags.Where(tag => !currentIds.Contains(tag.TransactionTagId)))
        {
            transaction.TransactionTags.Add(added);
        }
    }

    private Task EnsureContactIsValid(Guid? contactId, CancellationToken cancellationToken = default) =>
        TransactionWriteRules.EnsureContactIsValidAsync(contactLookup, contactId, cancellationToken);

    public async Task Delete(Guid id, CancellationToken cancellationToken = default)
    {
        var transaction = await context.Transactions.FirstOrDefaultAsync(e => e.TransactionId == id, cancellationToken);
        if (transaction is null)
        {
            return;
        }

        context.Transactions.Remove(transaction);
        await SaveOrConflictAsync(cancellationToken);
    }

    /// <summary>Scheduled and Overdue are the server's to assign: a caller could otherwise hide real money from every total.</summary>
    private static void EnsureStatusIsPosted(TransactionStatus status)
    {
        if (TransactionStatusRules.IsUnpaid(status))
        {
            throw new DomainValidationException(
                "Only a contract's schedule can create a scheduled or overdue transaction.",
                TransactionStatusRules.ReservedCode, nameof(NewTransaction.Status));
        }
    }

    // Status is a concurrency token, and the global handler does not map its failure.
    private async Task SaveOrConflictAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainConflictException("The transaction was changed since it was read. Reload it and try again.");
        }
    }

    /// <summary>
    /// Attaches an already-uploaded file to the transaction, or returns <c>null</c> when the transaction
    /// does not exist. A file already attached to it is a <see cref="DomainConflictException"/>, never a
    /// silent re-type of the existing link — the same rule as the other four surfaces (issue #287 H3).
    /// </summary>
    public Task<ExistingTransactionFile?> AttachFileToTransaction(Guid transactionId, Guid fileId, string userId, Context.TransactionFileType type = Context.TransactionFileType.Other, CancellationToken cancellationToken = default) =>
        FileLinks.Attach(transactionId, fileId, userId, (link, _) =>
        {
            link.Type = type;
            return Task.CompletedTask;
        }, cancellationToken);

    /// <summary>The transaction's files, oldest attachment first; <c>null</c> when the transaction does not exist.</summary>
    public Task<List<ExistingTransactionFile>?> GetFiles(Guid transactionId, CancellationToken cancellationToken = default) =>
        FileLinks.List(transactionId, cancellationToken);

    /// <summary>
    /// Removes the link row only. <c>false</c> when the transaction does not exist or the file is not
    /// attached to it — a <c>404</c>, never a silent success.
    /// </summary>
    public Task<bool> DetachFileFromTransaction(Guid transactionId, Guid fileId, CancellationToken cancellationToken = default) =>
        FileLinks.Detach(transactionId, fileId, cancellationToken);

    private static readonly OwnedFileSurface<TransactionFile, ExistingTransactionFile> FileSurface = new()
    {
        OwnerNoun = "transaction",
        Links = context => context.TransactionFiles,
        OwnerExists = (context, id, ct) => context.Transactions.AnyAsync(t => t.TransactionId == id, ct),
        OwnerId = f => f.TransactionId,
        Create = (transactionId, fileId) => new TransactionFile
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            FileMetadataId = fileId,
            AttachedAtUtc = default,
        },
        ToDto = file => file.Adapt<ExistingTransactionFile>(),
    };

    private OwnedFileLinks<TransactionFile, ExistingTransactionFile> FileLinks =>
        fileLinks ??= new(context, FileSurface, contactLookup, timeProvider);

    private OwnedFileLinks<TransactionFile, ExistingTransactionFile>? fileLinks;
}
