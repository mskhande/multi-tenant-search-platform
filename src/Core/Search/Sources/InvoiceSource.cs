using System.Text.Json.Serialization;

namespace Core.Search.Sources;

// OWNER: Invoice team

public sealed class InvoiceSource : DocumentTypeSource<InvoiceHeader, InvoiceLine>
{
    public override int DocTypeId => 4;
    public override string Key => "invoice";
    protected override string ProcedureName => "dbo.Invoice_GetForSearch";
}

public sealed class InvoiceHeader : HeaderRow<InvoiceLine>
{
    public string SupplierInvoiceNumber { get; init; } = "";
    [JsonConverter(typeof(DateConverter))] public DateTime InvoiceDate { get; init; }
    [JsonConverter(typeof(DateConverter))] public DateTime? DueDate { get; init; }
    public decimal SubTotal { get; init; }
    public decimal TaxAmount { get; init; }
    public byte? MatchStatus { get; init; }
    public byte? PaymentStatus { get; init; }
}

/// <summary>Item comes from the PO line; a non-PO invoice has neither.</summary>
public sealed class InvoiceLine : LineRow
{
    public long? OrderLineId { get; init; }
    public string Description { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal LineAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public byte? MatchStatus { get; init; }
    public decimal? QuantityVariance { get; init; }
    public decimal? PriceVariance { get; init; }
}
