using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.App.Views;
using SnapFind.Core.Plugins;
using SnapFind.Core.Search;
using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32.Threading;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class ResultBadgeTests
{
    private static UnifiedSearchItem Item(string name, string kind = "file", bool folder = false)
        => new(@"C:\虚拟\" + name, name, "", folder, 0, kind, []);

    [Theory]
    [InlineData("照片.JpEg", "file", "image", "图片")]
    [InlineData("电影.MP4", "file", "video", "视频")]
    [InlineData("音乐.flac", "file", "audio", "音频")]
    [InlineData("材料.PDF", "file", "document", "文档")]
    [InlineData("副本.tar.gz", "file", "archive", "压缩包")]
    [InlineData("软件.exe", "file", "executable", "程序")]
    [InlineData("应用.exe", "app", "app", "应用")]
    [InlineData("同名.png", "folder", "folder", "目录")]
    [InlineData("构建.csproj", "file", "code", "代码")]
    [InlineData(".gitignore", "file", "file", "文件")]
    [InlineData("说明", "file", "file", "文件")]
    [InlineData("未命中.xyz123", "file", "file", "文件")]
    [InlineData("未命中.png", "", "unknown", "未知")]
    [InlineData("未知类型", "other", "unknown", "未知")]
    [InlineData("求和", "calc", "calc", "计算")]
    [InlineData("工具", "system", "system", "命令")]
    [InlineData("插件", "script", "plugin", "插件")]
    public void LabelsAndStableKeys(string name, string sourceKind, string kind, string label)
    {
        var row = new LauncherResultItemVm(Item(name, sourceKind));
        Assert.Equal(kind, row.BadgeKind);
        Assert.Equal(label, row.BadgeText);
        Assert.True(row.HasBadge);
        Assert.Equal(sourceKind, row.SourceKind);
    }

    [Fact]
    public void ExtensionRegistration_PrefersFirstMatch_AndPreservesNonFileKindsAndSorting()
    {
        var registry = new ResultTypeRegistry();
        string? warning = registry.Register(PluginManifest.Parse("""
            { "id":"design","type":"fileTypes","fileTypes":[
                {"id":"artwork","label":"设计稿","extensions":[".PSd",".psB"]},
                {"id":"model","label":"3D 模型","extensions":[".psd",".model"]},
                {"id":"bad","label":"无效","extensions":["*","../.exe",""]},
                {"id":"missing","label":" ","extensions":[".dat"]},
                {"id":"control","label":"破\n损","extensions":[".bin"]}
            ]}
            """, "design"));

        Assert.NotNull(warning);
        Assert.Equal(3, registry.Count);
        UnifiedSearchItem source = Item("项目.PSD");
        Assert.Equal(new ResultType("type:design:artwork", "设计稿"), registry.Resolve(source));
        Assert.Equal("3D 模型", registry.Resolve(Item("示例.model")).Label);
        Assert.Equal("应用", registry.Resolve(Item("项目.psd", "app")).Label);
        Assert.Equal("目录", registry.Resolve(Item("目录.psd", folder: true)).Label);
        Assert.Equal("命令", registry.Resolve(Item("项目.psd", "system")).Label);
        Assert.Equal("图片", registry.Resolve(Item("项目.jpg")).Label);
        Assert.Equal("文件", registry.Resolve(Item("项目.dat")).Label);
        Assert.Equal(ResultCategory.Image, ResultCategoryClassifier.Classify(source));
        Assert.Equal("plugin:design", registry.Resolve(source with { PluginId = "design", DelegatesExecution = true }).Kind);
    }

    private static ThemeParseResult ParseTheme(string badges)
    {
        var dark = new JsonObject();
        foreach (string key in ThemeFileParser.RequiredTokenKeys) dark[key] = "#202020";
        dark["resultBadges"] = JsonNode.Parse(badges);
        return ThemeFileParser.Parse(new JsonObject { ["dark"] = dark }.ToJsonString(), "example");
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"image":"#fff"}""")]
    [InlineData("""{"image":{"foreground":"bad"}}""")]
    [InlineData("""{"plugin":{"notAColor":"#abc"}}""")]
    public void InvalidColors_RejectTheTheme(string input)
    {
        ThemeParseResult result = ParseTheme(input);
        Assert.False(result.Success);
        Assert.Contains("dark.resultBadges", result.ErrorSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Badge_ReactsToTypeAndAppearanceChanges_AndInheritsUnspecifiedColors()
    {
        using var sta = new StaWorkerQueue();
        await sta.InvokeAsync(() =>
        {
            var parsed = ParseTheme("""
                {
                    "type:design:artwork":{"foreground":"#F1E2A3"},
                    "file":{"background":"#222233"},
                    "plugin":{"foreground":"#8899CC"},
                    "plugin:example":{"border":"#EEFFFF"}
                }
                """);
            Assert.True(parsed.Success, parsed.ErrorSummary);
            var text = new TextBlock();
            var border = new Border { Child = text };
            ResultBadge.SetKind(border, "type:design:artwork");
            border.Resources = ThemeResourceBuilder.Build(parsed.Theme!.Dark, true);
            Assert.Equal(Color.FromRgb(0xF1, 0xE2, 0xA3), ((SolidColorBrush)text.Foreground).Color);
            Assert.Equal(Color.FromRgb(0x22, 0x22, 0x33), ((SolidColorBrush)border.Background).Color);
            ResultBadge.SetKind(border, "plugin:example");
            Assert.Equal(Color.FromRgb(0x88, 0x99, 0xCC), ((SolidColorBrush)text.Foreground).Color);
            Assert.Equal(Color.FromRgb(0xEE, 0xFF, 0xFF), ((SolidColorBrush)border.BorderBrush).Color);
            ResultBadge.SetKind(border, "app");
            Brush dark = text.Foreground;
            border.Resources = ThemeResourceBuilder.Build(parsed.Theme.Light, false);
            Assert.NotEqual(((SolidColorBrush)dark).Color, ((SolidColorBrush)text.Foreground).Color);
            Assert.True(text.Foreground.IsFrozen);
        }, TimeSpan.FromSeconds(10));
    }
}
