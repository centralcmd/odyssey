namespace Odyssey.Dtos.Finance;

/// <summary>
/// The years a file's three dates may fall in: what MariaDB's <c>datetime</c> can store, not a judgement about plausible
/// document dates. Named by the server's rule and by the client's early check, so the two cannot differ.
/// </summary>
public static class FileDetailsBounds
{
    public const int MinYear = 1000;

    public const int MaxYear = 9999;
}
