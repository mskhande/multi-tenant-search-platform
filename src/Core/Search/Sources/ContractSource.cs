using System.Text.Json.Serialization;

namespace Core.Search.Sources;

// OWNER: Contract team

public sealed class ContractSource : DocumentTypeSource<ContractHeader, ContractLine>
{
    public override int DocTypeId => 5;
    public override string Key => "contract";
    protected override string ProcedureName => "dbo.Contract_GetForSearch";

    /// <summary>Contracts have a 5th result set: clauses.</summary>
    protected override async Task ReadExtrasAsync(IResultSets sets, IReadOnlyList<ContractHeader> headers)
    {
        var clauses = (await sets.ReadAsync<ContractClause>()).ToLookup(x => x.DocumentId);
        foreach (var header in headers)
            header.Clauses = clauses[header.DocumentId].ToArray();
    }
}

public sealed class ContractHeader : HeaderRow<ContractLine>
{
    [JsonConverter(typeof(DateConverter))] public DateTime StartDate { get; init; }
    [JsonConverter(typeof(DateConverter))] public DateTime? EndDate { get; init; }
    public bool AutoRenew { get; init; }
    public short? NoticePeriodDays { get; init; }
    public string? PaymentTerms { get; init; }
    public decimal SpendToDate { get; init; }
    public IReadOnlyList<ContractClause> Clauses { get; set; } = [];
}

public sealed class ContractLine : LineRow
{
    public int? CategoryId { get; init; }
    public decimal AgreedUnitPrice { get; init; }
    public byte UomId { get; init; }
    public decimal? MinQuantity { get; init; }
    public decimal? MaxQuantity { get; init; }
    [JsonConverter(typeof(DateConverter))] public DateTime? ValidFrom { get; init; }
    [JsonConverter(typeof(DateConverter))] public DateTime? ValidTo { get; init; }
}

public sealed class ContractClause : SearchRow
{
    public long ClauseId { get; init; }
    public string ClauseCode { get; init; } = "";
    public string Title { get; init; } = "";
    public string ClauseText { get; init; } = "";
}
