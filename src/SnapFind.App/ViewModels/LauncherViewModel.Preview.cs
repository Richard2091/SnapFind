using System.Windows.Media;
using SnapFind.App.Services;

namespace SnapFind.App.ViewModels;

public sealed record ActionPreviewContent(string Title, ImageSource? Image = null, string? Text = null);

public sealed partial class LauncherViewModel
{
    private CancellationTokenSource? _previewRequest;

    public ActionPreviewContent? ActionPreview { get; private set; }

    private void ClearPreview()
    {
        _previewRequest?.Cancel();
        _previewRequest?.Dispose();
        _previewRequest = null;
        if (ActionPreview is null) return;
        ActionPreview = null;
        OnPropertyChanged(nameof(ActionPreview));
    }

    private async Task ShowPreviewAsync(LauncherResultItemVm item)
    {
        if (!_launcherVisible || !IsActionMenuOpen || IsProcessActionPending ||
            item.Source.DelegatesExecution || item.SourceKind != "file" || item.IsDir || !item.IsFileSystemItem) return;
        _previewRequest = new CancellationTokenSource();
        CancellationToken ct = _previewRequest.Token;
        try
        {
            ActionPreviewContent? preview = await FilePreviewService.LoadAsync(item.ItemKey, ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested || preview is null || !ReferenceEquals(SelectedItem, item) ||
                !_launcherVisible || !IsActionMenuOpen || IsProcessActionPending) return;
            ActionPreview = preview;
            OnPropertyChanged(nameof(ActionPreview));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
