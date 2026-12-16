using System.Text.Json.Serialization;

namespace Core.Search.Sources;

// OWNER: Purchase Order team

public sealed class PurchaseOrderSource : DocumentTypeSource<PurchaseOrderHeader, PurchaseOrderLine>
{
    public override int DocTypeId => 2;
    public override string Key => "purchaseOrder";
    protected override string ProcedureName => "dbo.PurchaseOrder_GetForSearch";
}

public sealed class PurchaseOrderHeader : HeaderRow<PurchaseOrderLine>
{
    [JsonConverter(typeof(DateConverter))] public DateTime OrderDate { get; init; }
    [JsonConverter(typeof(DateConverter))] public DateTime? RequiredByDate { get; init; }
    public string? PaymentTerms { get; init; }
    public decimal SubTotal { get; init; }
    public decimal TaxAmount { get; init; }
}

public sealed class PurchaseOrderLine : LineRow
{
    public long? RequisitionLineId { get; init; }
    public long? ContractLineId { get; init; }
    public string Description { get; init; } = "";
    public int? CategoryId { get; init; }
    public decimal Quantity { get; init; }
    public byte UomId { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal LineAmount { get; init; }
    public decimal ReceivedQuantity { get; init; }
    public decimal InvoicedQuantity { get; init; }
    public byte? LineStatus { get; init; }
}
