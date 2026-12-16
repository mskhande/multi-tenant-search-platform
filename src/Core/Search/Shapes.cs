using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Core.Search;

// ------------------------------------------------------------------ in and out of the builder

/// <summary>One document to build: its ID and type.</summary>
public sealed record DocRef(long DocumentId, int DocTypeId);

/// <summary>The finished search document. Version = SQL RowVersion (Elasticsearch external version).</summary>
public sealed record SearchDoc(long DocumentId, long Version, bool IsDeleted, IReadOnlyDictionary<string, object> Content)
{
    public string ToJson(bool indented = false) =>
        JsonSerializer.Serialize(Content, indented ? SearchJson.Indented : SearchJson.Compact);
}

/// <summary>
/// What a team hands back. Body = its own object. SubType, Supplier and Links are team data in a fixed
/// format; only the platform puts them into "document". OwnCommon: only when UsesDocumentData = false.
/// </summary>
public sealed record TypePart(
    object Body, int? SubTypeId, string? SubTypeName, IdName? Supplier,
    IReadOnlyList<DocumentLink> Links, CommonPart? OwnCommon = null);

public sealed record DocumentLink(int LinkedDocTypeId, long LinkedDocumentId);

/// <summary>The common part of one document as read from SQL, including its access fields.</summary>
public sealed record CommonPart(
    CommonRow Row, IReadOnlyList<StakeholderRow> Stakeholders,
    IReadOnlyList<NodeRow> Categories, IReadOnlyList<NodeRow> Organisations, IReadOnlyList<NodeRow> Regions);

// ------------------------------------------------------------------ "document" object (platform only)

public sealed record IdName(long Id, string? Name);

public sealed class DocumentPart
{
    public long DocumentId { get; init; }
    public string DocumentCode { get; init; } = "";
    public int DocTypeId { get; init; }
    public string DocumentName { get; init; } = "";
    public int StatusId { get; init; }
    public string StatusName { get; init; } = "";
    public int? SubTypeId { get; init; }
    public string? SubTypeName { get; init; }
    public long CreatorId { get; init; }
    public string CreatorName { get; init; } = "";
    public long ModifiedBy { get; init; }
    public string ModifiedByName { get; init; } = "";
    public string Currency { get; init; } = "";
    public decimal TotalAmount { get; init; }
    public int RevisionNo { get; init; }
    [JsonConverter(typeof(UtcDateTimeConverter))] public DateTime CreatedOn { get; init; }
    [JsonConverter(typeof(UtcDateTimeConverter))] public DateTime ModifiedOn { get; init; }
    public IdName? Supplier { get; init; }
    public IReadOnlyList<StakeholderPart>? Stakeholders { get; init; }
    public TreePart? Category { get; init; }
    public TreePart? Organisation { get; init; }
    public TreePart? Region { get; init; }
    /// <summary>DocTypeKey -> document IDs, e.g. contract: [77].</summary>
    public IReadOnlyDictionary<string, long[]>? LinkedDocuments { get; init; }
}

/// <summary>TypeKey pairs person + role in one number, so "where I am the approver" needs no nested type.</summary>
public sealed record StakeholderPart(long Id, int TypeId, long TypeKey, string Name, string TypeName)
{
    public const int TypeKeyMultiplier = 1000;
    public static long BuildTypeKey(long globalUserId, int typeId) => globalUserId * TypeKeyMultiplier + typeId;
}

/// <summary>Tree shape contract (ADR-004): the access rules support only this shape.</summary>
public sealed record TreePart(IReadOnlyList<IdName> Mapped, IReadOnlyList<int> PathIds);

// ------------------------------------------------------------------ rows of dbo.Document_GetForSearch

public sealed class CommonRow
{
    public long DocumentId { get; init; }
    public string DocumentCode { get; init; } = "";
    public string DocumentName { get; init; } = "";
    public int DocTypeId { get; init; }
    public long RowVersion { get; init; }
    public bool IsDeleted { get; init; }
    public byte StatusId { get; init; }
    public string StatusName { get; init; } = "";
    public long CreatorId { get; init; }
    public string CreatorName { get; init; } = "";
    public long ModifiedBy { get; init; }
    public string ModifiedByName { get; init; } = "";
    public string Currency { get; init; } = "";
    public decimal TotalAmount { get; init; }
    public int RevisionNo { get; init; }
    public DateTime CreatedOn { get; init; }
    public DateTime ModifiedOn { get; init; }
}

public sealed class StakeholderRow
{
    public long DocumentId { get; init; }
    public long StakeholderId { get; init; }
    public string StakeholderName { get; init; } = "";
    public byte StakeholderTypeId { get; init; }
    public string StakeholderTypeName { get; init; } = "";
}

public sealed class NodeRow
{
    public long DocumentId { get; init; }
    public int NodeId { get; init; }
    public string NodeName { get; init; } = "";
}

// ------------------------------------------------------------------ JSON

public static class SearchJson
{
    public static readonly JsonSerializerOptions Compact = Create(indented: false);
    public static readonly JsonSerializerOptions Indented = Create(indented: true);

    private static JsonSerializerOptions Create(bool indented) => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,                 // = field names in index_v1.json
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,      // a missing value is left out
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,             // readable names; goes to ES, never into HTML
        WriteIndented = indented,
    };
}

/// <summary>Business dates: 2026-12-03 (mapping format yyyy-MM-dd).</summary>
public sealed class DateConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDateTime();
    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>Audit times are stored in UTC: 2026-12-03T08:00:00.000Z.</summary>
public sealed class UtcDateTimeConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDateTime();
    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
}
