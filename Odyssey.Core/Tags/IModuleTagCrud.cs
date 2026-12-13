using Odyssey.Dtos;

namespace Odyssey.Core.Tags;

/// <summary>
/// The five operations a module-local tag resource answers, in the shape the shared tag controller base calls
/// (issue #718 DU-1). A module service whose public methods carry other names (<c>Get</c>, <c>Create</c>, …)
/// implements this explicitly, so its own surface does not change.
/// </summary>
/// <typeparam name="TExisting">The module's read DTO.</typeparam>
/// <typeparam name="TQuery">The module's list-query binding model.</typeparam>
/// <typeparam name="TNew">The module's create DTO.</typeparam>
/// <typeparam name="TUpdate">The module's full-replacement update DTO.</typeparam>
public interface IModuleTagCrud<TExisting, in TQuery, in TNew, in TUpdate>
    where TExisting : class
{
    Task<PagedResult<TExisting>> ListAsync(TQuery query, CancellationToken cancellationToken = default);

    Task<TExisting?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<TExisting> CreateAsync(TNew request, CancellationToken cancellationToken = default);

    /// <summary><c>null</c> for an unknown tag.</summary>
    Task<TExisting?> UpdateAsync(Guid id, TUpdate request, CancellationToken cancellationToken = default);

    /// <summary><c>false</c> for an unknown tag; a tag in use throws its module's <c>409</c>.</summary>
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
