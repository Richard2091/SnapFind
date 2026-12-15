namespace SnapFind.Core.Search.Sorting;

/// <summary>
/// Maps a unified search hit to its most specific <see cref="ResultCategory"/>.
/// </summary>
public static class ResultCategoryClassifier
{
    private static readonly Dictionary<string, ResultCategory> ExtensionMap = BuildExtensionMap();

    /// <summary>
    /// Returns the most specific category, or <c>null</c> for non-file-system results (calculator, commands, plugins).
    /// </summary>
    public static ResultCategory? Classify(UnifiedSearchItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Classify(item.SourceKind, item.IsDir, item.Title, item.ItemKey);
    }

    public static ResultCategory? Classify(string sourceKind, bool isDir, string title, string itemKey)
    {
        if (string.Equals(sourceKind, "app", StringComparison.OrdinalIgnoreCase))
        {
            return ResultCategory.Application;
        }

        bool isFileSystemKind =
            string.Equals(sourceKind, "file", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(sourceKind, "folder", StringComparison.OrdinalIgnoreCase);
        if (!isFileSystemKind)
        {
            return null;
        }

        if (isDir || string.Equals(sourceKind, "folder", StringComparison.OrdinalIgnoreCase))
        {
            return ResultCategory.Folder;
        }

        string ext = Path.GetExtension(string.IsNullOrEmpty(title) ? itemKey : title);
        return ext.Length > 1 && ExtensionMap.TryGetValue(ext, out ResultCategory specific)
            ? specific
            : ResultCategory.File;
    }

    /// <summary>
    /// Position of the item's type in <paramref name="priority"/>; file sub-types fall back to the generic
    /// <see cref="ResultCategory.File"/> entry. Unlisted types share rank <c>priority.Count</c>.
    /// </summary>
    public static int GetRank(ResultCategory? category, IReadOnlyList<ResultCategory> priority)
    {
        ArgumentNullException.ThrowIfNull(priority);
        if (category is not { } specific)
        {
            return priority.Count;
        }

        int idx = IndexOf(priority, specific);
        if (idx < 0 && SortCatalog.IsFileSubtype(specific))
        {
            idx = IndexOf(priority, ResultCategory.File);
        }

        return idx < 0 ? priority.Count : idx;
    }

    private static int IndexOf(IReadOnlyList<ResultCategory> list, ResultCategory value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == value) return i;
        }

        return -1;
    }

    private static Dictionary<string, ResultCategory> BuildExtensionMap()
    {
        var map = new Dictionary<string, ResultCategory>(StringComparer.OrdinalIgnoreCase);

        void Add(ResultCategory category, params string[] extensions)
        {
            foreach (string ext in extensions)
            {
                map[ext] = category;
            }
        }

        Add(ResultCategory.Document,
            ".doc", ".docx", ".docm", ".dot", ".dotx", ".rtf", ".odt", ".pdf", ".txt", ".md", ".markdown",
            ".xls", ".xlsx", ".xlsm", ".xlsb", ".ods", ".csv", ".tsv",
            ".ppt", ".pptx", ".pptm", ".odp", ".key", ".pages", ".numbers",
            ".wps", ".et", ".dps", ".epub", ".mobi", ".azw3", ".chm", ".xps", ".one", ".tex", ".log");
        Add(ResultCategory.Image,
            ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".heif",
            ".avif", ".svg", ".ico", ".psd", ".ai", ".raw", ".cr2", ".nef", ".arw", ".dng", ".xcf", ".sketch", ".fig");
        Add(ResultCategory.Video,
            ".mp4", ".m4v", ".mkv", ".mov", ".avi", ".wmv", ".flv", ".webm", ".mpg", ".mpeg", ".m2ts",
            ".3gp", ".rmvb", ".rm", ".vob");
        Add(ResultCategory.Audio,
            ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".ape", ".alac", ".aiff", ".mid", ".midi");
        Add(ResultCategory.Archive,
            ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".lz", ".lzma", ".cab", ".iso",
            ".img", ".wim", ".jar", ".apk", ".nupkg");
        Add(ResultCategory.Executable,
            ".exe", ".msi", ".msix", ".appx", ".appxbundle", ".msixbundle", ".bat", ".cmd", ".com", ".ps1",
            ".vbs", ".scr", ".appref-ms");
        Add(ResultCategory.Code,
            ".cs", ".csproj", ".sln", ".slnx", ".xaml", ".vb", ".fs", ".c", ".h", ".cpp", ".cc", ".cxx", ".hpp",
            ".java", ".kt", ".kts", ".scala", ".go", ".rs", ".py", ".rb", ".php", ".swift", ".m", ".mm", ".dart",
            // ".ts" is far more often TypeScript than MPEG-TS on a developer workstation.
            ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx", ".vue", ".svelte", ".html", ".htm", ".css", ".scss", ".sass",
            ".less", ".json", ".jsonc", ".xml", ".yaml", ".yml", ".toml", ".ini", ".config", ".props", ".targets",
            ".sql", ".sh", ".bash", ".zsh", ".psm1", ".lua", ".r", ".pl", ".gradle", ".cmake", ".proto", ".graphql");

        return map;
    }
}
