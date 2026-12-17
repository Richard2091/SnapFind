using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.Sqlite;
using SnapFind.Protocol;

namespace SnapFind.Core.Frecency;

public sealed record FrecencyEntry(
    string ItemKey,
    string Title,
    string Subtitle,
    bool IsDir,
    int LaunchCount,
    long LastUsedUtcTicks,
    string Kind = "file");

public sealed record HotMatch(FrecencyEntry Entry, double Score, double FrecencyBoost);

/// <summary>
/// High-speed in-memory Frecency hot table (&lt; 5,000 items, &lt; 0.05 ms scan) backed asynchronously by SQLite.
/// </summary>
public sealed class FrecencyStore : IAsyncDisposable
{
    private const int MaxHotEntries = 5_000;
    private static readonly double HalfLifeDays = 7.0;

    private readonly string _connectionString;
    private readonly ConcurrentDictionary<string, FrecencyEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private bool _initialized;

    public FrecencyStore(string dbPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        string? dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true
        }.ToString();
    }

    public int Count => _entries.Count;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized) return;

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized) return;

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using (SqliteCommand pragma = conn.CreateCommand())
            {
                pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
                await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (SqliteCommand ddl = conn.CreateCommand())
            {
                ddl.CommandText =
                    """
                    CREATE TABLE IF NOT EXISTS frecency_items (
                        item_key TEXT PRIMARY KEY,
                        title TEXT NOT NULL,
                        subtitle TEXT NOT NULL,
                        is_dir INTEGER NOT NULL,
                        launch_count INTEGER NOT NULL,
                        last_used_utc_ticks INTEGER NOT NULL,
                        kind TEXT NOT NULL DEFAULT 'file'
                    );
                    """;
                await ddl.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using SqliteCommand select = conn.CreateCommand();
            select.CommandText =
                $"""
                SELECT item_key, title, subtitle, is_dir, launch_count, last_used_utc_ticks, kind
                FROM frecency_items
                ORDER BY last_used_utc_ticks DESC
                LIMIT {MaxHotEntries};
                """;

            await using SqliteDataReader reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var entry = new FrecencyEntry(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3) != 0,
                    reader.GetInt32(4),
                    reader.GetInt64(5),
                    reader.GetString(6));
                _entries[entry.ItemKey] = entry;
            }

            _initialized = true;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task RecordLaunchAsync(
        string itemKey,
        string title,
        string subtitle,
        bool isDir,
        string kind = "file",
        long? utcTicksOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemKey);
        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        long nowTicks = utcTicksOverride ?? DateTime.UtcNow.Ticks;
        FrecencyEntry updated = _entries.AddOrUpdate(
            itemKey,
            key => new FrecencyEntry(key, title, subtitle, isDir, 1, nowTicks, kind),
            (_, prev) => prev with
            {
                Title = title,
                Subtitle = subtitle,
                IsDir = isDir,
                LaunchCount = prev.LaunchCount + 1,
                LastUsedUtcTicks = Math.Max(prev.LastUsedUtcTicks, nowTicks),
                Kind = kind
            });

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO frecency_items (item_key, title, subtitle, is_dir, launch_count, last_used_utc_ticks, kind)
                VALUES ($key, $title, $sub, $dir, $cnt, $ticks, $kind)
                ON CONFLICT(item_key) DO UPDATE SET
                    title = excluded.title,
                    subtitle = excluded.subtitle,
                    is_dir = excluded.is_dir,
                    launch_count = excluded.launch_count,
                    last_used_utc_ticks = excluded.last_used_utc_ticks,
                    kind = excluded.kind;
                """;
            cmd.Parameters.AddWithValue("$key", updated.ItemKey);
            cmd.Parameters.AddWithValue("$title", updated.Title);
            cmd.Parameters.AddWithValue("$sub", updated.Subtitle);
            cmd.Parameters.AddWithValue("$dir", updated.IsDir ? 1 : 0);
            cmd.Parameters.AddWithValue("$cnt", updated.LaunchCount);
            cmd.Parameters.AddWithValue("$ticks", updated.LastUsedUtcTicks);
            cmd.Parameters.AddWithValue("$kind", updated.Kind);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public bool TryGetEntry(string itemKey, [MaybeNullWhen(false)] out FrecencyEntry entry)
        => _entries.TryGetValue(itemKey, out entry);

    public double GetBoost(string itemKey, long? nowUtcTicks = null)
    {
        if (!_entries.TryGetValue(itemKey, out FrecencyEntry? entry))
        {
            return 0;
        }

        return ComputeBoost(entry, nowUtcTicks ?? DateTime.UtcNow.Ticks);
    }

    public static double ComputeBoost(FrecencyEntry entry, long nowUtcTicks)
    {
        double ageDays = Math.Max(0, (nowUtcTicks - entry.LastUsedUtcTicks) / (double)TimeSpan.TicksPerDay);
        double decay = Math.Pow(0.5, ageDays / HalfLifeDays);
        return 420.0 * Math.Log2(1.0 + entry.LaunchCount) * (0.30 + 0.70 * decay);
    }

    public IReadOnlyList<HotMatch> QueryHot(string query, int maxResults = 30, long? nowUtcTicks = null)
    {
        long now = nowUtcTicks ?? DateTime.UtcNow.Ticks;
        string q = query.Trim();
        List<HotMatch> hits = [];

        foreach (FrecencyEntry entry in _entries.Values)
        {
            double boost = ComputeBoost(entry, now);
            if (string.IsNullOrEmpty(q))
            {
                hits.Add(new HotMatch(entry, 500 + boost, boost));
                continue;
            }

            int baseMatch = 0;
            if (string.Equals(Path.GetFileNameWithoutExtension(entry.Title), q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entry.Title, q, StringComparison.OrdinalIgnoreCase))
            {
                baseMatch = 1000;
            }
            else if (entry.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            {
                baseMatch = 700;
            }
            else if (entry.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                baseMatch = 350;
            }
            else if (FuzzyMatch.IsMatch(entry.Title, q))
            {
                baseMatch = 250;
            }
            else if (!IsLocalFileSystemPath(entry.ItemKey) && entry.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                baseMatch = 220;
            }

            if (baseMatch > 0)
            {
                hits.Add(new HotMatch(entry, baseMatch + boost, boost));
            }
        }

        hits.Sort(static (a, b) => b.Score.CompareTo(a.Score));
        if (hits.Count > maxResults)
        {
            hits.RemoveRange(maxResults, hits.Count - maxResults);
        }

        return hits;
    }

    /// <summary>
    /// Asynchronously validates unconfirmed local file paths (strictly skipping \\server UNC paths) and prunes deleted files.
    /// </summary>
    public async Task<int> PruneMissingLocalPathsAsync(IEnumerable<string> candidateKeys, CancellationToken cancellationToken = default)
    {
        List<string> missing = [];
        foreach (string key in candidateKeys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsLocalFileSystemPath(key))
            {
                continue;
            }

            if (!Path.Exists(key))
            {
                missing.Add(key);
            }
        }

        if (missing.Count == 0)
        {
            return 0;
        }

        foreach (string m in missing)
        {
            _entries.TryRemove(m, out _);
        }

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = conn.BeginTransaction();

            foreach (string m in missing)
            {
                await using SqliteCommand cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM frecency_items WHERE item_key = $key;";
                cmd.Parameters.AddWithValue("$key", m);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }

        return missing.Count;
    }

    public static bool IsLocalFileSystemPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false; // Strictly skip UNC network paths to prevent hanging.
        }

        return path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
    }

    public async ValueTask DisposeAsync()
    {
        await _dbLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            SqliteConnection.ClearPool(conn);
        }
        finally
        {
            _dbLock.Release();
            _dbLock.Dispose();
        }
    }
}
