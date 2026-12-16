using System.Diagnostics.CodeAnalysis;

namespace SnapFind.Engine.Storage;

[Flags]
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Matches engine specification.")]
public enum EntryFlags : byte
{
    None = 0,
    IsDirectory = 1 << 0,
    IsDeleted = 1 << 1,
    HasCjk = 1 << 2,
    IsHiddenOrSystem = 1 << 3,
    IsExcluded = 1 << 4,
    // Retain the node's own match independently of an excluded ancestor being moved.
    MatchesNameExclusion = 1 << 5,
    // The child USN record arrived first. Reserve a hidden parent slot keyed by FRN.
    IsPendingDirectory = 1 << 6
}
