using System.Text.Json.Serialization;

namespace Core.Search.Sources;

// OWNER: Goods Receipt team

public sealed class GoodsReceiptSource : DocumentTypeSource<GoodsReceiptHeader, GoodsReceiptLine>
{
    public override int DocTypeId => 3;
    public override string Key => "goodsReceipt";
    protected override string ProcedureName => "dbo.GoodsReceipt_GetForSearch";
}

public sealed class GoodsReceiptHeader : HeaderRow<GoodsReceiptLine>
{
    [JsonConverter(typeof(DateConverter))] public DateTime ReceiptDate { get; init; }
    [JsonIgnore] public long? ReceivedById { get; init; }
    [JsonIgnore] public string? ReceivedByName { get; init; }
    public IdName? ReceivedBy => ReceivedById is long id ? new IdName(id, ReceivedByName) : null;
    public string? DeliveryNoteNumber { get; init; }
}

/// <summary>Item and description come from the purchase order line (derived fields, ADR-004).</summary>
public sealed class GoodsReceiptLine : LineRow
{
    public long OrderLineId { get; init; }
    public string Description { get; init; } = "";
    public decimal ReceivedQuantity { get; init; }
    public decimal AcceptedQuantity { get; init; }
    public decimal RejectedQuantity { get; init; }
    public string? RejectionReason { get; init; }
}
