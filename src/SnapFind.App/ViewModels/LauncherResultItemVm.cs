using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using SnapFind.Core.Frecency;
using SnapFind.Core.Search;

namespace SnapFind.App.ViewModels;

public sealed class LauncherResultItemVm : INotifyPropertyChanged
{
    private ImageSource? _iconSource;
    private string _metadataText;

    public LauncherResultItemVm(UnifiedSearchItem source)
    {
        Source = source;
        _metadataText = FormatDefaultBadge(source.SourceKind, source.IsDir);
    }

    public UnifiedSearchItem Source { get; }
    public string ItemKey => Source.ItemKey;
    public string Title => Source.Title;
    public string Subtitle => Source.Subtitle;
    public int[][] MatchRanges => Source.MatchRanges;
    public bool IsDir => Source.IsDir;
    public string SourceKind => Source.SourceKind;
    public bool IsFileSystemItem => FrecencyStore.IsLocalFileSystemPath(Source.ItemKey);

    public string BadgeText => SourceKind switch
    {
        "calc" => "计算",
        "system" => "命令",
        "app" => "应用",
        "folder" => "目录",
        _ => string.Empty
    };

    public bool HasBadge => !string.IsNullOrEmpty(BadgeText);

    public ImageSource? IconSource
    {
        get => _iconSource;
        set
        {
            if (!ReferenceEquals(_iconSource, value))
            {
                _iconSource = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasRealIcon));
            }
        }
    }

    public bool HasRealIcon => _iconSource is not null;

    public string MetadataText
    {
        get => _metadataText;
        set
        {
            if (_metadataText != value)
            {
                _metadataText = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static string FormatDefaultBadge(string kind, bool isDir)
    {
        if (kind == "calc") return "Enter 复制";
        if (kind == "system") return "Enter 执行";
        if (kind == "app") return "启动应用";
        return isDir ? "文件夹" : string.Empty;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
