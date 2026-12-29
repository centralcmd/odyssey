namespace Odyssey.Dtos;

/// <summary>
/// What kind of document a file is — one list for every place a file can be attached (issue #792 §4). Stored once, on the
/// file, so it reads the same everywhere.
/// </summary>
/// <remarks>
/// The ordinals are a wire and persistence contract: never renumbered or reused; a new member takes the next free number.
/// <see cref="Other"/> is <c>0</c>, so an unset type can never read as a meaningful one. Every member is an unverified
/// label: <see cref="Signed"/> is no evidence that an agreement was executed. <see cref="Statement"/> alone has an effect:
/// it makes a document attached to an account eligible for AI analysis.
/// </remarks>
public enum FileType
{
    Other = 0,
    Amendment = 1,
    Contract = 2,
    Correspondence = 3,
    CreditNote = 4,
    Deed = 5,
    Documentation = 6,
    Draft = 7,
    Drawing = 8,
    Inspection = 9,
    InsurancePolicy = 10,
    Invoice = 11,
    LoanAgreement = 12,
    Maintenance = 13,
    PaymentConfirmation = 14,
    Prospectus = 15,
    PurchaseAgreement = 16,
    Quote = 17,
    Receipt = 18,
    Registration = 19,
    RepaymentSchedule = 20,
    Signed = 21,
    Statement = 22,
    Tax = 23,
    TaxAssessment = 24,
    TaxReturn = 25,
    Valuation = 26,
    Warranty = 27,
}
