using SnapFind.Engine.Pinyin;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class PinyinNameMatcherTests
{
    [Theory]
    [InlineData("微信", "weixin")]
    [InlineData("微信", "WeiXin")]
    [InlineData("微信", "wx")]
    [InlineData("微信", "wxin")]
    [InlineData("微信", "weix")]
    [InlineData("微信", "wei xin")]
    [InlineData("微信", "wei'xin")]
    [InlineData("企业微信", "qywx")]
    [InlineData("企业微信", "qiye")]
    [InlineData("腾讯QQ", "txqq")]
    [InlineData("腾讯QQ", "tengxunqq")]
    [InlineData("QQ音乐", "qqyy")]   // 乐: polyphone alt reading "yue"
    [InlineData("QQ音乐", "qqyinle")] // 乐: primary reading "le"
    [InlineData("网易云音乐", "wyy")]
    [InlineData("钉钉 (测试版)", "dingdingce")]
    public void Match_Prefix(string name, string query)
    {
        PinyinNameMatcher? matcher = PinyinNameMatcher.TryCreate(name);
        Assert.NotNull(matcher);
        Assert.Equal(PinyinMatchKind.Prefix, matcher.Match(query));
    }

    [Theory]
    [InlineData("企业微信", "weixin")]
    [InlineData("企业微信", "wx")]
    [InlineData("网易云音乐", "yinyue")]
    public void Match_Contains(string name, string query)
    {
        PinyinNameMatcher? matcher = PinyinNameMatcher.TryCreate(name);
        Assert.NotNull(matcher);
        Assert.Equal(PinyinMatchKind.Contains, matcher.Match(query));
    }

    [Theory]
    [InlineData("微信", "weixing")]
    [InlineData("微信", "xw")]
    [InlineData("微信", "wix")]
    [InlineData("微信", "微信")]   // non-ASCII queries are left to literal matching
    [InlineData("微信", "")]
    [InlineData("腾讯QQ", "txq q2")]
    public void Match_None(string name, string query)
    {
        PinyinNameMatcher? matcher = PinyinNameMatcher.TryCreate(name);
        Assert.NotNull(matcher);
        Assert.Equal(PinyinMatchKind.None, matcher.Match(query));
    }

    [Theory]
    [InlineData("Visual Studio Code")]
    [InlineData("")]
    [InlineData(null)]
    public void TryCreate_ReturnsNull_WithoutChinese(string? name)
    {
        Assert.Null(PinyinNameMatcher.TryCreate(name));
    }
}
