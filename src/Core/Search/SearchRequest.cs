namespace Core.Search;

/// <summary>
/// What a caller may ask for. This is the full allow-list: the API rejects any other field with 400.
/// Nothing here can widen access; the tenant and the user come only from the token.
/// </summary>
public sealed record SearchRequest
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxDepth = 10_000;          // = index.max_result_window (Elasticsearch default)
    public const int MaxTextLength = 200;
    public const int MaxListLength = 100;

    /// <summary>Search text. Null or blank = browse (newest modified first).</summary>
    public string? Text { get; init; }

    public IReadOnlyList<int>? DocTypeIds { get; init; }
    public IReadOnlyList<int>? StatusIds { get; init; }
    public IReadOnlyList<int>? SupplierIds { get; init; }
    public IReadOnlyList<long>? CreatorIds { get; init; }      // GlobalUserIds

    /// <summary>Creation date (UTC), both ends included.</summary>
    public DateOnly? CreatedFrom { get; init; }
    public DateOnly? CreatedTo { get; init; }

    public decimal? AmountMin { get; init; }
    public decimal? AmountMax { get; init; }

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = DefaultPageSize;

    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    /// <summary>Field name -> problem. Empty = valid.</summary>
    public IReadOnlyDictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();

        if (Text?.Length > MaxTextLength)
            errors["text"] = [$"At most {MaxTextLength} characters."];

        CheckList("docTypeIds", DocTypeIds);
        CheckList("statusIds", StatusIds);
        CheckList("supplierIds", SupplierIds);
        CheckList("creatorIds", CreatorIds);

        if (CreatedFrom > CreatedTo)
            errors["createdFrom"] = ["Must not be after createdTo."];
        if (CreatedTo == DateOnly.MaxValue)
            errors["createdTo"] = ["Date is out of range."];
        if (AmountMin > AmountMax)
            errors["amountMin"] = ["Must not be greater than amountMax."];

        if (Page < 1)
            errors["page"] = ["Starts at 1."];
        if (PageSize is < 1 or > MaxPageSize)
            errors["pageSize"] = [$"Must be 1 to {MaxPageSize}."];
        else if (Page >= 1 && (long)Page * PageSize > MaxDepth)
            errors["page"] = [$"Only the first {MaxDepth:N0} results can be paged. Narrow the search with filters."];

        return errors;

        // An empty list is an error: an empty value never silently means "everything" (ADR-003).
        void CheckList<T>(string name, IReadOnlyList<T>? values)
        {
            if (values is null) return;
            if (values.Count == 0)
                errors[name] = ["Must not be empty. Leave it out for no filter."];
            else if (values.Count > MaxListLength)
                errors[name] = [$"At most {MaxListLength} values."];
        }
    }
}

/// <summary>One searched field and its weight (dbo.SearchFieldBoost, ADR-004).</summary>
public sealed record FieldBoost(string Field, decimal Boost);
