using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFind.App.Services;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class FilePreviewTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("SnapFind_Preview_");

    public void Dispose() => _dir.Delete(recursive: true);

    [Theory]
    [InlineData(65001)]
    [InlineData(1200)]
    [InlineData(1201)]
    [InlineData(12000)]
    [InlineData(12001)]
    [InlineData(936)]
    public async Task SourceText_WithCommonEncodings_IsDecodedAndReleased(int codePage)
    {
        string path = Path.Combine(_dir.FullName, "示例.cs");
        const string source = "// 中文注释\r\n\t文件预览";
        var encoding = codePage == 936 ? CodePagesEncodingProvider.Instance.GetEncoding(codePage)! : Encoding.GetEncoding(codePage);
        await File.WriteAllTextAsync(path, source, encoding);
        var content = await FilePreviewService.LoadAsync(path);
        Assert.NotNull(content);
        Assert.Equal(source, content.Text);
        Assert.Null(content.Image);
        using var acquired = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task Utf8WithoutBom_CapsReadsWithoutBreakingCharacters()
    {
        string path = Path.Combine(_dir.FullName, "示例.txt");
        await File.WriteAllTextAsync(path, new string('测', 10000), new UTF8Encoding(false));
        var content = await FilePreviewService.LoadAsync(path);
        Assert.Equal(new string('测', 1024) + "…", content?.Text);
    }

    [Theory]
    [InlineData("样本.png")]
    [InlineData("样本.txt")]
    [InlineData("样本.md")]
    [InlineData("样本.exe")]
    [InlineData("样本.url")]
    [InlineData("样本.mp4")]
    public async Task BinaryInvalidAndMissingFiles_ReturnNoPreview(string name)
    {
        string path = Path.Combine(_dir.FullName, name);
        Assert.Null(await FilePreviewService.LoadAsync(path));
        await File.WriteAllBytesAsync(path, [0, 0, 5, 20, 0xAF, 0xBC, 0, 0]);
        Assert.Null(await FilePreviewService.LoadAsync(path));
    }

    [Theory]
    [InlineData(@"\\server\share\文件.txt")]
    [InlineData(@"\\?\C:\文件.txt")]
    [InlineData("https://example.com/文件.txt")]
    [InlineData("相对路径.txt")]
    [InlineData(@"C:\本地.txt:额外数据.txt")]
    public async Task NonLocalInputs_AreIgnored(string path) =>
        Assert.Null(await FilePreviewService.LoadAsync(path));

    [Fact]
    public async Task OversizedImagesLockedFilesAndCancellation_ReturnPromptly()
    {
        string path = Path.Combine(_dir.FullName, "过大.png");
        using (var stream = File.Create(path))
        {
            stream.SetLength(25 * 1024 * 1024);
            Assert.Null(await FilePreviewService.LoadAsync(path));
        }
        Assert.Null(await FilePreviewService.LoadAsync(path));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FilePreviewService.LoadAsync(path, new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(960, 480)]
    [InlineData(480, 960)]
    public async Task RealPng_PreservesAspectRatio_FreezesAndReleasesFile(int width, int height)
    {
        string path = Path.Combine(_dir.FullName, "图片.png");
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null,
            Enumerable.Repeat((byte)120, width * height).ToArray(), width);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var file = File.Create(path)) encoder.Save(file);
        var preview = await FilePreviewService.LoadAsync(path);
        var bitmap = Assert.IsAssignableFrom<BitmapSource>(preview?.Image);
        Assert.True(bitmap.IsFrozen);
        Assert.Equal(width / 2, bitmap.PixelWidth);
        Assert.Equal(height / 2, bitmap.PixelHeight);
        using var acquired = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }
}
