using System.Security;
using System.Security.Principal;
using Microsoft.Win32;
using SnapFind.Protocol;

namespace SnapFind.Service;

/// <summary>
/// Hides other users' private profile trees (<c>C:\Users\&lt;OtherUser&gt;\...</c>) from search results.
/// The profile folder entry itself (e.g. <c>C:\Users\Bob</c>) stays visible, matching what any user can list in Explorer.
/// </summary>
public sealed class UserProfilePathFilter
{
    private static readonly HashSet<string> SharedProfileFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Public",
        "Default",
        "Default User",
        "All Users"
    };

    private readonly string[] _blockedRoots;

    public UserProfilePathFilter(IEnumerable<string> blockedRoots)
    {
        ArgumentNullException.ThrowIfNull(blockedRoots);

        _blockedRoots = blockedRoots
            .Select(Normalize)
            .Where(static root => root.Length > 0 && !IsVolumeRoot(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static UserProfilePathFilter None { get; } = new([]);

    public IReadOnlyList<string> BlockedRoots => _blockedRoots;

    public bool IsEmpty => _blockedRoots.Length == 0;

    /// <summary>True when <paramref name="path"/> is a blocked profile root or lies inside one.</summary>
    public bool IsAtOrUnderBlockedRoot(string? path)
    {
        if (IsEmpty || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string normalized = Normalize(path);
        foreach (string root in _blockedRoots)
        {
            if (normalized.Length == root.Length)
            {
                if (string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (normalized.Length > root.Length &&
                     normalized[root.Length] == '\\' &&
                     normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public bool Hides(SearchResultDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return IsAtOrUnderBlockedRoot(item.ParentPath);
    }

    /// <summary>
    /// Builds the filter for one client. Blocked = every real-user profile in ProfileList that is not the client's,
    /// plus every non-shared folder under the profiles directory (catches orphaned profiles), minus the client's own profile.
    /// Unknown client SID ⇒ every non-shared profile is blocked (fail closed).
    /// </summary>
    public static UserProfilePathFilter ForClient(
        string? clientSid,
        IEnumerable<string> profilesDirectoryChildren,
        IReadOnlyDictionary<string, string> profilePathsBySid)
    {
        ArgumentNullException.ThrowIfNull(profilesDirectoryChildren);
        ArgumentNullException.ThrowIfNull(profilePathsBySid);

        string? ownProfile = null;
        if (!string.IsNullOrEmpty(clientSid) &&
            profilePathsBySid.TryGetValue(clientSid, out string? ownPath) &&
            !string.IsNullOrWhiteSpace(ownPath))
        {
            ownProfile = Normalize(ownPath);
        }

        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (KeyValuePair<string, string> entry in profilePathsBySid)
        {
            if (!IsInteractiveUserSid(entry.Key) ||
                string.Equals(entry.Key, clientSid, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(entry.Value))
            {
                continue;
            }

            blocked.Add(Normalize(entry.Value));
        }

        foreach (string child in profilesDirectoryChildren)
        {
            string normalized = Normalize(child);
            if (normalized.Length == 0 || SharedProfileFolderNames.Contains(Path.GetFileName(normalized)))
            {
                continue;
            }

            blocked.Add(normalized);
        }

        if (ownProfile is not null)
        {
            blocked.Remove(ownProfile);
        }

        blocked.RemoveWhere(static root => SharedProfileFolderNames.Contains(Path.GetFileName(root)));
        return new UserProfilePathFilter(blocked);
    }

    /// <summary>Reads <c>HKLM\...\ProfileList</c> and the profiles directory listing for the given client.</summary>
    public static UserProfilePathFilter CreateForClient(SecurityIdentifier? clientSid)
    {
        var profilePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? profilesDirectory = null;

        try
        {
            using RegistryKey? profileList = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");

            if (profileList is not null)
            {
                profilesDirectory = profileList.GetValue("ProfilesDirectory") as string;
                foreach (string sid in profileList.GetSubKeyNames())
                {
                    using RegistryKey? entry = profileList.OpenSubKey(sid);
                    if (entry?.GetValue("ProfileImagePath") is string imagePath && !string.IsNullOrWhiteSpace(imagePath))
                    {
                        profilePaths[sid] = imagePath;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Fall back to the directory listing below.
        }

        if (string.IsNullOrWhiteSpace(profilesDirectory))
        {
            string? systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
            profilesDirectory = string.IsNullOrEmpty(systemRoot) ? null : Path.Combine(systemRoot, "Users");
        }

        List<string> children = [];
        if (!string.IsNullOrWhiteSpace(profilesDirectory))
        {
            try
            {
                children.AddRange(Directory.EnumerateDirectories(Environment.ExpandEnvironmentVariables(profilesDirectory)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Without a listing we still block every other ProfileList entry.
            }
        }

        return ForClient(clientSid?.Value, children, profilePaths);
    }

    /// <summary>Local/domain accounts (S-1-5-21-*) and Entra ID accounts (S-1-12-1-*); excludes SYSTEM/LocalService/NetworkService.</summary>
    private static bool IsInteractiveUserSid(string sid)
        => sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) ||
           sid.StartsWith("S-1-12-1-", StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path)
    {
        string trimmed = path.Trim().Replace('/', '\\');
        if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }

        return trimmed.TrimEnd('\\');
    }

    /// <summary>Never let a bogus entry such as <c>C:\</c> hide a whole volume.</summary>
    private static bool IsVolumeRoot(string normalized) => normalized.Length <= 2;
}
