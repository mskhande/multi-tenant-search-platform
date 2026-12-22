namespace Core.Tests;

/// <summary>Finds files in the repo from the test output folder (walks up to MultiTenantSearch.slnx).</summary>
internal static class RepoFiles
{
    public static string Get(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MultiTenantSearch.slnx")))
            dir = dir.Parent;

        if (dir is null)
            throw new InvalidOperationException("Repo root (MultiTenantSearch.slnx) not found above " + AppContext.BaseDirectory);

        return Path.Combine(parts.Prepend(dir.FullName).ToArray());
    }
}
