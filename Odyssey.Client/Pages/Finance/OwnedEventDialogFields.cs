using Odyssey.ApiClient;

namespace Odyssey.Client.Pages.Finance;

/// <summary>
/// The field plumbing <see cref="AddContractEventDialog"/> and <see cref="AddPropertyEventDialog"/> share
/// (issue #718 DU-3). The rules each dialog mirrors — the type matrix, the system-only members, the copy —
/// stay in the dialog; which problem-details keys a dialog places inline is passed in explicitly.
/// </summary>
public static class OwnedEventDialogFields
{
    /// <summary>
    /// How far ahead of this clock a "has already happened" time may sit, mirroring the server's own
    /// tolerance: a minute, so an ordinary "now" survives a slightly fast clock.
    /// </summary>
    public static readonly TimeSpan FutureTolerance = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The picked date and time as a UTC instant. The two controls are local-kind values from the browser;
    /// the event's time is a UTC timestamp, so the kind is pinned here rather than left to whatever the
    /// serializer infers.
    /// </summary>
    public static DateTime? OccurredAtUtc(DateTime? date, TimeSpan? time) => date is { } day
        ? DateTime.SpecifyKind(day.Date + (time ?? TimeSpan.Zero), DateTimeKind.Utc)
        : null;

    /// <summary>A blank optional field is sent as absent, not as a string of spaces.</summary>
    public static string? Blank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// The server's message for a failure that belongs on one of the dialog's controls, or null to fall
    /// through to the toast. Matched on the problem-details <c>errors</c> key, never on message text, in
    /// the order <paramref name="fields"/> names them.
    /// </summary>
    public static (string Field, string Message)? InlineErrorFor(ApiProblem? problem, IReadOnlyList<string> fields)
    {
        if (problem?.Errors is not { } errors)
        {
            return null;
        }

        foreach (var field in fields)
        {
            if (errors.TryGetValue(field, out var messages) && messages.Length > 0)
            {
                return (field, messages[0]);
            }
        }

        return null;
    }
}
