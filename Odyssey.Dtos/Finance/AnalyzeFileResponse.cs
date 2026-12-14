namespace Odyssey.Dtos.Finance;

// ODY0003: these positional records predate the rule (issue #719); none is form-bound.
#pragma warning disable ODY0003

public sealed record AnalyzeFileResponse(Guid AnalysisJobId);
