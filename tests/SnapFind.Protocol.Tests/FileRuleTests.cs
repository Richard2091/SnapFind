using System.Text.Json;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Protocol.Tests;

public sealed class FileRuleTests
{
    [Theory]
    [InlineData("relative\\test", false)]
    [InlineData("C:folder", false)]
    [InlineData("C:\\*.tmp", false)]
    [InlineData("[", true)]
    [InlineData("(?=folder)", true)]
    [InlineData("", true)]
    public void InvalidInputIsRejectedBeforeSaving(string pattern, bool regex)
    {
        var rule = new FileRule(pattern, regex);
        Assert.False(rule.TryNormalize(out _));
        Assert.Throws<JsonException>(() => MachineExclusions.Parse(MachineExclusions.Serialize([rule])));
    }

    [Fact]
    public void MachinePolicyStoresExpandedPathsAndPreservesNameExpressions()
    {
        if (!OperatingSystem.IsWindows()) return;
        var input = new FileRule(@"%USERPROFILE%\Work\..\私人\");
        var name = new FileRule(@"^cache\.", true);
        Assert.True(input.TryNormalize(out var path));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "私人"), path.Pattern);
        Assert.Throws<JsonException>(() => MachineExclusions.Parse(MachineExclusions.Serialize([input])));
        FileRule[] rules = MachineExclusions.Parse(MachineExclusions.Serialize([path, name]));
        Assert.Equal([path, name], rules);
        Assert.Matches(rules[1].CreateRegex(), "CACHE.dat");
        Assert.Empty(MachineExclusions.Parse("[]"));
    }
}
