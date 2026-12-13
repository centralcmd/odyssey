using Odyssey.ApiClient;

namespace Odyssey.Client.Services;

/// <summary>
/// A reading from <see cref="SingleFlightCache{TValue}"/> that names its fallback.
/// </summary>
/// <param name="Value">The live value, or the fallback the caller supplied when the load failed.</param>
/// <param name="IsDegraded">
/// True when the load failed and <paramref name="Value"/> is the fallback. A caller that has a state for
/// "the server could not serve it" acts on this flag, not on the number.
/// </param>
public readonly record struct SingleFlightRead<TValue>(TValue Value, bool IsDegraded);

/// <summary>
/// The single-flight, session-lifetime slot every lookup cache composes (issue #718 DU-6): the
/// upload/import/account/contract/property limits and the map styles.
/// </summary>
/// <remarks>
/// <para>
/// <b>One request per session.</b> Readers that arrive while a load is in flight await that same task
/// rather than issuing their own, and a success is served from memory until <see cref="Invalidate"/>.
/// The shared load runs with <see cref="CancellationToken.None"/> and each reader awaits it with its own
/// token, so one reader's cancellation never cancels another reader's fetch.
/// </para>
/// <para>
/// <b>Failures are never cached.</b> A failed load (the loader returned <see langword="null"/>, or
/// threw) leaves the slot empty so the next reader retries. The slot is cleared only while it still
/// holds the failed task: an <see cref="Invalidate"/>, or a retry that already succeeded, may have
/// replaced it while the failed one was in flight.
/// </para>
/// <para>
/// <b>The fallback is the caller's.</b> <see cref="GetAsync(CancellationToken)"/> surfaces a failure as
/// <see langword="null"/> — <c>MapStylesCache</c> needs exactly that, since a client-held default style
/// is forbidden (<c>docs/architecture/maps.md</c>). <see cref="GetAsync(TValue, CancellationToken)"/>
/// substitutes a fallback and says so with <see cref="SingleFlightRead{TValue}.IsDegraded"/>.
/// </para>
/// </remarks>
public sealed class SingleFlightCache<TValue>
    where TValue : class
{
    private readonly Func<CancellationToken, Task<TValue?>> load;
    private Task<TValue?>? pending;

    /// <param name="load">
    /// Fetches the value; <see langword="null"/> means the load failed. It is always called with
    /// <see cref="CancellationToken.None"/> (see the remarks).
    /// </param>
    public SingleFlightCache(Func<CancellationToken, Task<TValue?>> load)
    {
        this.load = load;
    }

    /// <summary>
    /// A cache over a typed API call: a failed <see cref="ApiResult{T}"/>, a <c>503</c> included, or a
    /// success without a body is a failed load.
    /// </summary>
    public static SingleFlightCache<TValue> Over(Func<CancellationToken, Task<ApiResult<TValue>>> fetch) =>
        new(async ct =>
        {
            var result = await fetch(ct);
            return result.IsSuccess ? result.Value : null;
        });

    /// <summary>The value, or <see langword="null"/> when this load failed.</summary>
    public async Task<TValue?> GetAsync(CancellationToken ct = default)
    {
        var task = pending ??= load(CancellationToken.None);

        TValue? result;
        try
        {
            result = await task.WaitAsync(ct);
        }
        catch when (task.IsFaulted || task.IsCanceled)
        {
            // The load itself failed (not this reader's wait): never cache it.
            Forget(task);
            throw;
        }

        if (result is null)
        {
            Forget(task);
        }

        return result;
    }

    /// <summary>The value, or <paramref name="fallback"/> marked degraded when this load failed.</summary>
    public async Task<SingleFlightRead<TValue>> GetAsync(TValue fallback, CancellationToken ct = default)
    {
        var result = await GetAsync(ct);
        return result is null
            ? new SingleFlightRead<TValue>(fallback, IsDegraded: true)
            : new SingleFlightRead<TValue>(result, IsDegraded: false);
    }

    /// <summary>Drops the cached value; the next reader re-fetches.</summary>
    public void Invalidate() => pending = null;

    private void Forget(Task<TValue?> failed)
    {
        if (ReferenceEquals(pending, failed))
        {
            pending = null;
        }
    }
}
