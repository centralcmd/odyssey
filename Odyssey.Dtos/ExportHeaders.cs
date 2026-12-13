namespace Odyssey.Dtos;

/// <summary>
/// The custom response headers of the streaming exports (issue #343 §5/§11), named once so the API that writes them,
/// the CORS policy that exposes them and <c>Odyssey.ApiClient</c>, which reads them, share one symbol (issue #718, DU-5).
/// They are a wire contract.
/// </summary>
public static class ExportHeaders
{
    /// <summary>The row count an export promises, written before the first body byte (the completeness signal).</summary>
    public const string Rows = "X-Odyssey-Export-Rows";

    /// <summary>A trailer, set when the export stopped at the output byte cap before every matched row was written.</summary>
    public const string Truncated = "X-Odyssey-Export-Truncated";

    /// <summary>A trailer: how many rows the truncated document actually carries.</summary>
    public const string DeliveredRows = "X-Odyssey-Export-Delivered-Rows";
}
