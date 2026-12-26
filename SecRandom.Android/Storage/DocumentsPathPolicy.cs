namespace SecRandom.Android.Storage;

internal static class DocumentsPathPolicy
{
    internal static bool IsAccessible(string canonicalPath, string rootPath, string dataPath) =>
        (Same(canonicalPath, rootPath) || Same(canonicalPath, dataPath) || IsContainedBy(canonicalPath, dataPath))
        && !IsProtected(canonicalPath, dataPath);

    internal static bool CanMutate(string canonicalPath, string rootPath, string dataPath) =>
        IsAccessible(canonicalPath, rootPath, dataPath)
        && !Same(canonicalPath, rootPath)
        && !Same(canonicalPath, dataPath)
        && !ProtectedPaths(dataPath).Any(protectedPath => IsContainedBy(protectedPath, canonicalPath));

    // The provider can be started independently, including while the app is upgrading its data directory.
    private static IEnumerable<string> ProtectedPaths(string dataPath)
    {
        foreach (var config in new[] { Path.Combine(dataPath, "config"), Path.Combine(dataPath, "database", "config") })
        {
            yield return Path.Combine(config, "security");
            yield return Path.Combine(config, "voice");
        }
        yield return Path.Combine(dataPath, "database", "layout-v1");
        yield return Path.Combine(dataPath, ".secrandom-layout-v1.pending");
        yield return Path.Combine(dataPath, ".secrandom-layout.lock");
    }

    private static bool IsProtected(string path, string dataPath) =>
        ProtectedPaths(dataPath).Any(protectedPath => Same(path, protectedPath) || IsContainedBy(path, protectedPath));

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.Ordinal);

    private static bool IsContainedBy(string childPath, string parentPath) =>
        childPath.StartsWith(parentPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.Ordinal);
}
