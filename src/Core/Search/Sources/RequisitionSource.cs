using System.Text.Json.Serialization;

namespace Core.Search.Sources;

// OWNER: Requisition team

public sealed class RequisitionSource : DocumentTypeSource<RequisitionHeader, RequisitionLine>
{
    public override int DocTypeId => 1;
    public override string Key => "requisition";
    protected override string ProcedureName => "dbo.Requisition_GetForSearch";
}

public sealed class RequisitionHeader : HeaderRow<RequisitionLine>
{
    [JsonIgnore] public long RequesterId { get; init; }
    [JsonIgnore] public string? RequesterName { get; init; }
    public IdName Requester => new(RequesterId, RequesterName);
    [JsonConverter(typeof(DateConverter))] public DateTime? RequiredByDate { get; init; }
    public string? Justification { get; init; }
    public byte? BudgetCheckStatus { get; init; }
}

public sealed class RequisitionLine : LineRow
{
    public string Description { get; init; } = "";
    public int? CategoryId { get; init; }
    public decimal Quantity { get; init; }
    public byte UomId { get; init; }
    public decimal? EstimatedUnitPrice { get; init; }
    public decimal LineAmount { get; init; }
    public int? SuggestedSupplierId { get; init; }
    public decimal OrderedQuantity { get; init; }
    public byte? ConversionStatus { get; init; }
}
