using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;

namespace Odyssey.Core.Tags;

/// <summary>
/// The CRUD every module-local tag shares (issue #718 DU-1): name/description search, an archival-status filter, an
/// allowlisted sort with a key tie-break, case-insensitive name uniqueness across active and archived tags, a
/// full-replacement update that archives or restores, and a delete that refuses a tag in use (<c>409</c>, archive it
/// instead). Each module's service is a thin subclass that keeps its public type, method names and DTOs, and supplies
/// what differs: the in-use check, the duplicate-name message and the few policies below.
/// </summary>
/// <remarks>
/// The entity's key column is read from the EF model and queried through <see cref="EF.Property{TProperty}"/>, so the
/// entities keep their own key names (<c>JournalTagId</c>, …) and the model does not change.
/// </remarks>
public abstract class ModuleTagService<TEntity>
    where TEntity : class, IModuleTag
{
    private readonly string keyProperty;

    protected ModuleTagService(OdysseyContext context, TimeProvider? timeProvider)
    {
        Context = context;
        Clock = timeProvider ?? TimeProvider.System;
        keyProperty = context.Model.FindEntityType(typeof(TEntity))?.FindPrimaryKey()?.Properties.Single().Name
            ?? throw new InvalidOperationException($"{typeof(TEntity).Name} is not an entity with a single-column key.");
    }

    protected OdysseyContext Context { get; }

    protected TimeProvider Clock { get; }

    protected DbSet<TEntity> Tags => Context.Set<TEntity>();

    /// <summary>Whether the list search also matches the description (transaction tags search the name only).</summary>
    protected virtual bool SearchesDescription => true;

    /// <summary>
    /// Whether <see cref="UpdateTagAsync"/> looks the tag up before validating the icon and colour, so an unknown id
    /// with an invalid icon is a <c>404</c> rather than a <c>400</c> (transaction tags).
    /// </summary>
    protected virtual bool LooksUpBeforeValidating => false;

    /// <summary>
    /// Whether a delete that loses the race to a new link (the <c>RESTRICT</c> key refuses it) is answered with the
    /// same in-use conflict as the pre-check. Off, the driver error reaches the global handler as before.
    /// </summary>
    protected virtual bool BackstopsReferencedRow => false;

    /// <summary>The name as stored. Trimmed by default; transaction tags store the name as sent.</summary>
    protected virtual string StoredName(string name) => name.Trim();

    /// <summary>
    /// Whether a save's duplicate-key error is the name's unique index, to be answered with
    /// <see cref="NameTaken"/>. Off, the driver error reaches the global handler unchanged.
    /// </summary>
    protected virtual bool IsDuplicateName(DbUpdateException exception) => DbErrors.IsDuplicateKey(exception);

    /// <summary>A new, empty entity with <paramref name="name"/> (the entities' <c>Name</c> is <c>required</c>).</summary>
    protected abstract TEntity NewTag(string name);

    /// <summary>
    /// The <c>409</c> for a name another tag holds. <paramref name="existingName"/> is that tag's stored spelling and
    /// <paramref name="archived"/> whether it is archived; on a lost save race both are unknown, so the requested name
    /// and <c>false</c> are passed.
    /// </summary>
    protected abstract DomainConflictException NameTaken(string name, string existingName, bool archived);

    /// <summary>Why the tag cannot be deleted, as the exception to throw, or <c>null</c> when nothing blocks it.</summary>
    protected abstract Task<DomainException?> FindDeleteBlockerAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The shared in-use refusal: "Tag is in use by one or more <paramref name="pluralNoun"/>; …".</summary>
    protected static DomainConflictException InUse(string pluralNoun) =>
        new($"Tag is in use by one or more {pluralNoun}; archive it instead of deleting.");

    /// <summary>
    /// The duplicate-name refusal keyed to <c>Name</c>, naming an archived holder: "A <paramref name="label"/> named
    /// 'X' already exists[ but is archived. …]".
    /// </summary>
    protected static DomainConflictException NamedTagTaken(string label, string name, bool archived) =>
        new(archived
                ? $"A {label} named '{name}' already exists but is archived. Restore it, or rename it, to reuse the name."
                : $"A {label} named '{name}' already exists.",
            nameof(IModuleTag.Name));

    protected static IOrderedQueryable<TEntity> ByName(IQueryable<TEntity> query, bool ascending) =>
        ascending ? query.OrderBy(t => t.Name) : query.OrderByDescending(t => t.Name);

    /// <summary>Sorts on the derived archival flag: active before archived when ascending.</summary>
    protected static IOrderedQueryable<TEntity> ByStatus(IQueryable<TEntity> query, bool ascending) =>
        ascending ? query.OrderBy(t => t.Archived != null) : query.OrderByDescending(t => t.Archived != null);

    /// <summary>The untracked tags matching the list's search term and archival-status filter.</summary>
    protected IQueryable<TEntity> FilterTags(string? search, ArchivalStatus? status)
    {
        var query = Tags.AsNoTracking();

        var term = ListQuery.NormalizeSearch(search);
        if (term is not null)
        {
            var pattern = ListQuery.ContainsPattern(term);
            query = SearchesDescription
                ? query.Where(t => EF.Functions.Like(t.Name, pattern) ||
                                   (t.Description != null && EF.Functions.Like(t.Description, pattern)))
                : query.Where(t => EF.Functions.Like(t.Name, pattern));
        }

        return status switch
        {
            ArchivalStatus.Archived => query.Where(t => t.Archived != null),
            ArchivalStatus.Active => query.Where(t => t.Archived == null),
            _ => query,
        };
    }

    /// <summary>The key tie-break that makes every sort total, so paging is stable.</summary>
    protected IOrderedQueryable<TEntity> ThenByKey(IOrderedQueryable<TEntity> sorted) =>
        sorted.ThenBy(t => EF.Property<Guid>(t, keyProperty));

    /// <summary>
    /// Server-side paged list (issue #277): <see cref="FilterTags"/>, then <paramref name="order"/> (given the resolved
    /// direction, natural default ascending), the key tie-break and the window, mapped by <paramref name="map"/>.
    /// </summary>
    protected Task<PagedResult<TDto>> ListTagsAsync<TSortBy, TDto>(
        QueryParams<TSortBy> query,
        ArchivalStatus? status,
        Func<IQueryable<TEntity>, bool, IOrderedQueryable<TEntity>> order,
        Func<TEntity, TDto> map,
        CancellationToken cancellationToken)
        where TSortBy : struct, Enum
    {
        var ascending = ListQuery.Ascending(query.SortDir, naturalDefaultAscending: true);
        return ThenByKey(order(FilterTags(query.Search, status), ascending))
            .ToPagedResultAsync(query.Offset, query.Limit, map, cancellationToken);
    }

    protected Task<TEntity?> FindTagAsync(Guid id, bool tracked, CancellationToken cancellationToken) =>
        (tracked ? Tags : Tags.AsNoTracking())
            .FirstOrDefaultAsync(t => EF.Property<Guid>(t, keyProperty) == id, cancellationToken);

    protected async Task<TEntity> CreateTagAsync(
        string name, string? description, string? icon, string? color, CancellationToken cancellationToken)
    {
        TagIconGuard.EnsureKnown(icon);
        TagColorGuard.EnsureValid(color);
        var stored = StoredName(name);
        await EnsureNameAvailable(stored, null, cancellationToken);

        var tag = NewTag(stored);
        tag.Description = description;
        tag.Archived = null;
        tag.Icon = icon;
        tag.Color = HexColor.Normalize(color);

        Tags.Add(tag);
        await SaveGuardingDuplicateName(stored, cancellationToken);
        return tag;
    }

    /// <summary>
    /// Full replacement: an omitted icon, colour or description resets it, and <paramref name="archived"/> archives or
    /// restores. <c>null</c> for an unknown tag.
    /// </summary>
    protected async Task<TEntity?> UpdateTagAsync(
        Guid id, string name, string? description, string? icon, string? color, bool archived,
        CancellationToken cancellationToken)
    {
        if (!LooksUpBeforeValidating)
        {
            TagIconGuard.EnsureKnown(icon);
            TagColorGuard.EnsureValid(color);
        }

        var tag = await FindTagAsync(id, tracked: true, cancellationToken);
        if (tag is null)
        {
            return null;
        }

        if (LooksUpBeforeValidating)
        {
            TagIconGuard.EnsureKnown(icon);
            TagColorGuard.EnsureValid(color);
        }

        var stored = StoredName(name);
        await EnsureNameAvailable(stored, id, cancellationToken);

        tag.Name = stored;
        tag.Description = description;
        tag.Icon = icon;
        tag.Color = HexColor.Normalize(color);
        ApplyArchiveTransition(tag, archived);

        await SaveGuardingDuplicateName(stored, cancellationToken);
        return tag;
    }

    /// <summary><c>false</c> for an unknown tag; throws <see cref="FindDeleteBlockerAsync"/>'s answer for one in use.</summary>
    protected async Task<bool> DeleteTagAsync(Guid id, CancellationToken cancellationToken)
    {
        var tag = await FindTagAsync(id, tracked: true, cancellationToken);
        if (tag is null)
        {
            return false;
        }

        if (await FindDeleteBlockerAsync(id, cancellationToken) is { } blocker)
        {
            throw blocker;
        }

        Tags.Remove(tag);
        try
        {
            await Context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (BackstopsReferencedRow && (DbErrors.IsRowReferenced(exception) || DbErrors.IsReferencedRow(exception)))
        {
            // A link added between the check and the delete: the RESTRICT key is the backstop, and a fresh check
            // explains it the same way.
            Context.Entry(tag).State = EntityState.Unchanged;
            if (await FindDeleteBlockerAsync(id, cancellationToken) is { } raced)
            {
                throw raced;
            }

            throw;
        }

        return true;
    }

    /// <summary>
    /// A tag name is unique case-insensitively across ALL of the module's tags, archived ones included: an archived tag
    /// is not offered by the pickers, so reusing its name would put two tags with one name in the list the moment the
    /// archived one is restored.
    /// </summary>
    /// <remarks>
    /// The comparison is <see cref="StringComparison.OrdinalIgnoreCase"/> rather than a database collation, so it holds
    /// on the EF InMemory tiers, which have no collation at all. The unique index on <c>Name</c> is the other half; this
    /// is what turns the violation into an explaining <c>409</c>. Materialised rather than compared in SQL: EF cannot
    /// translate OrdinalIgnoreCase, and the tag table is small reference data the pickers already load whole.
    /// </remarks>
    private async Task EnsureNameAvailable(string name, Guid? excludeId, CancellationToken cancellationToken)
    {
        var candidate = name.Trim();
        if (candidate.Length == 0)
        {
            return;
        }

        var clash = (await Tags
                .AsNoTracking()
                .Where(t => excludeId == null || EF.Property<Guid>(t, keyProperty) != excludeId)
                .Select(t => new { t.Name, t.Archived })
                .ToListAsync(cancellationToken))
            .FirstOrDefault(t => string.Equals(t.Name, candidate, StringComparison.OrdinalIgnoreCase));

        if (clash is not null)
        {
            throw NameTaken(candidate, clash.Name, clash.Archived is not null);
        }
    }

    /// <summary>
    /// Saves, translating the unique index's duplicate-key error into the <b>same</b> <c>409</c> the pre-check throws,
    /// so the loser of a concurrent create or rename gets an answer the form can show.
    /// </summary>
    private async Task SaveGuardingDuplicateName(string name, CancellationToken cancellationToken)
    {
        try
        {
            await Context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsDuplicateName(exception))
        {
            // The failed write is still tracked; leaving it would flush on the next save. The winner's archived
            // state is not known here, so the message takes the plain form.
            Context.ChangeTracker.Clear();
            var candidate = name.Trim();
            throw NameTaken(candidate, candidate, archived: false);
        }
    }

    private void ApplyArchiveTransition(TEntity tag, bool requestedArchived)
    {
        var currentArchived = tag.Archived is not null;
        if (!currentArchived && requestedArchived)
        {
            tag.Archived = Clock.GetUtcNow().UtcDateTime;
        }
        else if (currentArchived && !requestedArchived)
        {
            tag.Archived = null;
        }
    }
}
