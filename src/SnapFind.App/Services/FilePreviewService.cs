using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;
using SnapFind.App.ViewModels;
using SnapFind.Core.Frecency;

namespace SnapFind.App.Services;

public static class FilePreviewService
{
    private const int TextByteLimit = 8192;
    private const int ImageByteLimit = 24 * 1024 * 1024;
    private const int MaxImageEdge = 480;
    private static readonly SemaphoreSlim Workers = new(2);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".jsonc", ".xml", ".html", ".htm", ".css",
        ".ini", ".config", ".yaml", ".yml", ".toml", ".cs", ".xaml", ".csproj", ".js", ".ts", ".tsx",
        ".jsx", ".py", ".java", ".kt", ".cpp", ".c", ".h", ".hpp", ".go", ".rs", ".sql", ".ps1",
        ".bat", ".cmd", ".sh", ".vue", ".srt", ".vtt"
    };

    public static async Task<ActionPreviewContent?> LoadAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!FrecencyStore.IsLocalFileSystemPath(path) || path.AsSpan(2).Contains(':')) return null;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool image = ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif";
        bool video = ext is ".mp4" or ".m4v" or ".mov" or ".avi" or ".mkv" or ".webm" or ".wmv";
        if (!image && !video && !TextExtensions.Contains(ext)) return null;
        if (!await Workers.WaitAsync(TimeSpan.FromMilliseconds(150), ct).ConfigureAwait(false)) return null;
        // Native decoders can outlive a cancelled request. Keep their slot until they really return.
        Task<ActionPreviewContent?> work = Task.Run(() =>
        {
            try
            {
                if (ct.IsCancellationRequested || !IsAvailableLocally(path)) return null;
                if (video) return VideoThumbnail.Read(path, MaxImageEdge);
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
                return image ? DecodeImage(input, ct) : ReadText(input);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or NotSupportedException or FormatException or COMException or System.Security.SecurityException)
            { return null; }
            finally { Workers.Release(); }
        }, CancellationToken.None);
        try { return await work.WaitAsync(Timeout, ct).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }
    }

    private static bool IsAvailableLocally(string path)
    {
        const FileAttributes Placeholder = FileAttributes.Offline | FileAttributes.ReparsePoint |
            (FileAttributes)0x40000 | (FileAttributes)0x400000; // RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS
        string fullPath = Path.GetFullPath(path);
        string root = Path.GetPathRoot(fullPath)!;
        if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return false;
        // Walk from the drive down so a junction cannot redirect a later attribute check to a network share.
        string current = root;
        foreach (string part in fullPath[root.Length..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & Placeholder) != 0) return false;
        }
        return (File.GetAttributes(fullPath) & FileAttributes.Directory) == 0;
    }

    private static ActionPreviewContent? DecodeImage(FileStream file, CancellationToken ct)
    {
        long length = file.Length;
        if (length is 0 or > ImageByteLimit) return null;
        byte[] data = new byte[(int)length];
        file.ReadExactly(data);
        if (ct.IsCancellationRequested) return null;
        ReadOnlySpan<byte> header = data;
        if (!header.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10]) &&
            !header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) && !header.StartsWith("BM"u8) &&
            !header.StartsWith("GIF87a"u8) && !header.StartsWith("GIF89a"u8)) return null;
        using var stream = new MemoryStream(data, writable: false);
        var source = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.None).Frames[0];
        int width = source.PixelWidth;
        int height = source.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 40_000_000 || Math.Max(width, height) > 20000)
            return null;
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.StreamSource = stream;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (width >= height) bitmap.DecodePixelWidth = Math.Min(width, MaxImageEdge);
        else bitmap.DecodePixelHeight = Math.Min(height, MaxImageEdge);
        bitmap.EndInit();
        bitmap.Freeze();
        return new("图片预览", bitmap);
    }

    private static ActionPreviewContent? ReadText(FileStream file)
    {
        Span<byte> bytes = stackalloc byte[TextByteLimit];
        int read = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (read == 0) return null;
        ReadOnlySpan<byte> data = bytes[..read];
        bool truncated = file.Length > read;
        string text;
        if (data.StartsWith(Encoding.UTF32.Preamble)) text = Decode(data[4..], new UTF32Encoding(false, true, true), truncated);
        else if (data.StartsWith((ReadOnlySpan<byte>)[0, 0, 0xFE, 0xFF])) text = Decode(data[4..], new UTF32Encoding(true, true, true), truncated);
        else if (data.StartsWith(Encoding.Unicode.Preamble)) text = Decode(data[2..], new UnicodeEncoding(false, true, true), truncated);
        else if (data.StartsWith(Encoding.BigEndianUnicode.Preamble)) text = Decode(data[2..], new UnicodeEncoding(true, true, true), truncated);
        else if (data.StartsWith(Encoding.UTF8.Preamble)) text = Decode(data[3..], new UTF8Encoding(false, true), truncated);
        else
        {
            if (data.Contains((byte)0)) return null;
            try { text = Decode(data, new UTF8Encoding(false, true), truncated); }
            catch (DecoderFallbackException)
            {
                var encoding = CodePagesEncodingProvider.Instance.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                if (encoding is null) return null;
                text = Decode(data, encoding, truncated);
            }
        }
        if (string.IsNullOrWhiteSpace(text) || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return null;
        const int maxChars = 1024;
        int count = Math.Min(text.Length, maxChars);
        if (char.IsHighSurrogate(text[count - 1])) count--;
        return new("文本预览", Text: text[..count] + (truncated || text.Length > count ? "…" : string.Empty));
    }

    private static string Decode(ReadOnlySpan<byte> data, Encoding encoding, bool truncated)
    {
        // An incomplete character at the byte limit is not a failed encoding detection.
        var output = new char[encoding.GetMaxCharCount(data.Length)];
        int length = encoding.GetDecoder().GetChars(data, output, flush: !truncated);
        return new string(output, 0, length);
    }
}
