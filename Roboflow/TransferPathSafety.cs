namespace Roboflow;

public static class TransferPathSafety
{
    public static string Normalize(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath)
            ?? throw new IOException("The path has no filesystem root.");
        var currentPath = root;
        var segments = fullPath[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            currentPath = Path.Combine(currentPath, segment);
            FileSystemInfo? entry = Directory.Exists(currentPath)
                ? new DirectoryInfo(currentPath)
                : File.Exists(currentPath)
                    ? new FileInfo(currentPath)
                    : null;

            if (entry is null || (entry.Attributes & FileAttributes.ReparsePoint) == 0 ||
                entry.LinkTarget is null)
                continue;

            var resolvedTarget = entry.ResolveLinkTarget(returnFinalTarget: true);
            if (resolvedTarget is not null)
                currentPath = Path.GetFullPath(resolvedTarget.FullName);
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentPath));
    }

    public static bool PathsOverlap(string first, string second) =>
        IsSameOrChildPath(first, second) || IsSameOrChildPath(second, first);

    private static bool IsSameOrChildPath(string candidate, string parent)
    {
        if (string.Equals(candidate, parent, StringComparison.OrdinalIgnoreCase))
            return true;

        var parentPrefix = Path.EndsInDirectorySeparator(parent)
            ? parent
            : parent + Path.DirectorySeparatorChar;
        return candidate.StartsWith(parentPrefix, StringComparison.OrdinalIgnoreCase);
    }
}
