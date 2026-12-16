using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using SnapFind.App.Services;
using SnapFind.Core.Frecency;
using SnapFind.Core.Plugins;
using SnapFind.Core.Search;
using SnapFind.Platform.Win32;

namespace SnapFind.App.ViewModels;

public sealed class LauncherResultItemVm : INotifyPropertyChanged
{
    private ImageSource? _iconSource;
    private string _metadataText;

    public LauncherResultItemVm(UnifiedSearchItem source, ResultTypeRegistry? types = null)
    {
        Source = source;
        if (source.SourceKind == "system" && !source.DelegatesExecution)
            _iconSource = CommonToolIcons.ForResult(source.ItemKey);
        ResultType badge = (types ?? ResultTypeRegistry.Default).Resolve(source);
        BadgeKind = badge.Kind;
        BadgeText = badge.Label;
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

    public string BadgeKind { get; }
    public string BadgeText { get; }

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

    internal IReadOnlyList<RunningApplicationInstance> Instances { get; private set; } = [];
    public bool IsRunning => Instances.Count > 0;
    public bool HasUnresponsiveInstance => Instances.Any(instance => instance.IsUnresponsive);
    public string RunningLabel
    {
        get
        {
            if (!IsRunning) return string.Empty;
            int unresponsive = Instances.Count(instance => instance.IsUnresponsive);
            if (Instances.Count == 1) return unresponsive == 0 ? "运行中" : "运行中，窗口无响应";
            string label = $"运行中，共 {Instances.Count} 个实例";
            return unresponsive == 0 ? label : $"{label}，其中 {unresponsive} 个无响应";
        }
    }

    internal void SetInstances(IReadOnlyList<RunningApplicationInstance> instances)
    {
        if (Instances.SequenceEqual(instances)) return;
        Instances = instances;
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(HasUnresponsiveInstance));
        OnPropertyChanged(nameof(RunningLabel));
    }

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
