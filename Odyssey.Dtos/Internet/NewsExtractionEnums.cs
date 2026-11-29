using System.Text.Json.Serialization;

namespace Odyssey.Dtos.Internet;

// Full-article extraction (issue #605 §4). Wire enums serialise by name through TolerantEnumConverter; the stored
// ordinals are a persistence contract and are never renumbered.

/// <summary>A feed's extraction mode (§4.1): never, on a user's request, or automatically for a short feed body.</summary>
[JsonConverter(typeof(TolerantEnumConverter<NewsExtractionMode>))]
public enum NewsExtractionMode : byte
{
    Off = 1,
    Manual = 2,
    Auto = 3,
    Unknown = byte.MaxValue,
}

/// <summary>How an extracted copy is produced (§4.2): the in-process extractor, or the AI extractor.</summary>
[JsonConverter(typeof(TolerantEnumConverter<NewsExtractionMethod>))]
public enum NewsExtractionMethod : byte
{
    Standard = 1,
    Ai = 2,
    Unknown = byte.MaxValue,
}

/// <summary>The latest request's outcome (§4.2). A stored copy is described separately and survives a failed re-run.</summary>
[JsonConverter(typeof(TolerantEnumConverter<NewsExtractionStatus>))]
public enum NewsExtractionStatus : byte
{
    Queued = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    ShorterThanFeed = 4,
    NoContent = 5,
    Unknown = byte.MaxValue,
}

/// <summary>Who started the latest request (§4.2): a user's press, or the client acting on <c>autoEligible</c>.</summary>
[JsonConverter(typeof(TolerantEnumConverter<NewsExtractionTrigger>))]
public enum NewsExtractionTrigger : byte
{
    User = 1,
    Auto = 2,
    Unknown = byte.MaxValue,
}

/// <summary>
/// How one AI send ended (§4.5), on the append-only transfer log. Server-only: no response carries it.
/// </summary>
public enum NewsAiTransferOutcome : byte
{
    Succeeded = 1,

    /// <summary>The request reached the processor and produced no stored copy.</summary>
    Failed = 2,

    /// <summary>The lease expired after the transfer started; the job never re-sends.</summary>
    Interrupted = 3,

    /// <summary>The credential became unusable after the stamp: nothing left the deployment, the day count was refunded.</summary>
    NotSent = 4,
}
