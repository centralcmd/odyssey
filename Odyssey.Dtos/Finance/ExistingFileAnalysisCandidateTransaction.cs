namespace Odyssey.Dtos.Finance;

// ODY0003: these positional records predate the rule (issue #719); none is form-bound.
#pragma warning disable ODY0003

public sealed record ExistingFileAnalysisCandidateTransaction(
    Guid Id,
    DateTime TransactionDate,
    DateTime? BookingDate,
    string Description,
    string? Merchant,
    string? CategoryHint,
    decimal Amount,
    string Currency,
    string? ExternalId,
    string? ReferenceNumber,
    decimal? LlmConfidence,
    string? LlmModel,
    CandidateTransactionReviewStatus ReviewStatus,
    DateTime? ReviewedAt,
    // ── AI matching (issue #266) ──
    Guid? MatchedContactId,
    string? MatchedContactName,
    List<Guid> MatchedTagIds,
    decimal? MerchantMatchConfidence,
    decimal? CategoryMatchConfidence,
    MatchMethod MatchMethod
);
