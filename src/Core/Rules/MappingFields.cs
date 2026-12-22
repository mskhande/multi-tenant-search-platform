using System.Text.Json;

namespace Core.Rules;

/// <summary>
/// Every field path in the search index mapping, e.g. "document.category.pathIds".
/// Read from es/tenant-template/index_v1.json (the same mapping for every tenant, ADR-004).
/// Used by RuleValidator: a rule word must point to fields that really exist (decision 6, case 3).
/// </summary>
public sealed class MappingFields
{
    private readonly HashSet<string> _paths;

    public MappingFields(IEnumerable<string> paths) => _paths = new HashSet<string>(paths, StringComparer.Ordinal);

    public bool Contains(string path) => _paths.Contains(path);

    public int Count => _paths.Count;

    public static MappingFields FromFile(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        if (!json.RootElement.TryGetProperty("mappings", out var mappings) ||
            !mappings.TryGetProperty("properties", out var properties))
            throw new InvalidDataException($"'{path}' has no mappings.properties.");

        var paths = new List<string>();
        Walk(properties, prefix: "", paths);
        return new MappingFields(paths);
    }

    // Objects add their own path and recurse; multi-fields (e.g. name.keyword) are added too.
    private static void Walk(JsonElement properties, string prefix, List<string> paths)
    {
        foreach (var p in properties.EnumerateObject())
        {
            var path = prefix.Length == 0 ? p.Name : $"{prefix}.{p.Name}";
            paths.Add(path);

            if (p.Value.TryGetProperty("properties", out var children))
                Walk(children, path, paths);

            if (p.Value.TryGetProperty("fields", out var multiFields))
                foreach (var f in multiFields.EnumerateObject())
                    paths.Add($"{path}.{f.Name}");
        }
    }
}
