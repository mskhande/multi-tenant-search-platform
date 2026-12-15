namespace DataGenerator;

// Fixed IDs used by the generator. Masters (DocumentType, Status, StakeholderType, DocumentSubType, UoM)
// come from 007_reference_data.sql and must match it exactly; checks 18-19 in
// tests/007_reference_data_checks.sql guard the sub-types.
// Workflow codes (MatchStatus, PaymentStatus, LineStatus, ...) have NO master table by design
// (product-team fields, ADR-002); their values are defined here and listed in docs/test-data.md.
// They move to /Core together with the API.

public enum DocType { Requisition = 1, PurchaseOrder = 2, GoodsReceipt = 3, Invoice = 4, Contract = 5 }

public enum DocStatus : byte
{
    Draft = 1, Submitted = 2, Approved = 3, Rejected = 4, SentToSupplier = 5, PartiallyReceived = 6,
    Received = 7, Closed = 8, Cancelled = 9, Active = 10, Expired = 11
}

public enum StakeholderKind : byte
{
    Requester = 1, Approver = 2, Buyer = 3, Receiver = 4, ApClerk = 5, ContractOwner = 6, Observer = 7, OnBehalfOf = 8
}

/// <summary>DocumentSubType IDs seeded by 007 (block 14).</summary>
public static class SubTypes
{
    public const byte ReqGoods = 1, ReqServices = 2;
    public const byte PoStandard = 1, PoBlanket = 2;
    public const byte GrStandard = 1;
    public const byte InvPoBased = 1, InvNonPo = 2;
    public const byte ConSupply = 1, ConService = 2;
}

/// <summary>UoM IDs seeded by 007 (block 6).</summary>
public static class UoMs
{
    public const byte Each = 1, Hour = 8, Month = 9;
}

// ---- Workflow codes (no master table) ----
public enum MatchStatus : byte { Matched = 1, Disputed = 2 }
public enum PaymentStatus : byte { Unpaid = 1, Paid = 2 }
public enum PoLineStatus : byte { Open = 1, PartiallyReceived = 2, Received = 3, Closed = 4 }
public enum ConversionStatus : byte { NotConverted = 1, PartiallyConverted = 2, Converted = 3 }
public enum BudgetCheckStatus : byte { Passed = 1, Failed = 2 }

/// <summary>Document code rules (ADR-002, test-data.md).</summary>
public static class DocumentCodes
{
    public const string Currency = "USD";              // Phase 1: USD only
    public const int PlantedRangeStart = 900_001;       // planted test docs use 900001+ (session 9)
    public const int MaxRandomPerTypePerYear = PlantedRangeStart - 1;
    public const string TempPrefix = "TMP-";            // replaced by the post-load renumber step
}
