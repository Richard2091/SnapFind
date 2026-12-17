using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SnapFind.Protocol;

namespace SnapFind.App.Views;

public partial class AdvancedSearchPanel : UserControl
{
    private const long Megabyte = 1024 * 1024;
    private bool _updating = true;
    private string? _folder;
    private DateTime _lastDate;

    public void RefreshRelativeDates()
    {
        if (_lastDate != DateTime.Today && Dates.SelectedIndex is >= 1 and <= 4)
            UpdateFilters();
    }

    public AdvancedSearchPanel()
    {
        InitializeComponent();
        _updating = false;
    }

    public event EventHandler? FiltersChanged;
    public AdvancedSearchFilter? Advanced { get; private set; }
    public string? ScopePath { get; private set; }

    private void OnReset(object sender, RoutedEventArgs e) => Reset();

    public void Reset()
    {
        _updating = true;
        foreach (var group in new[] { Kinds, Dates, Sizes, Scopes })
            group.SelectedIndex = 0;
        FirstDate.Clear();
        LastDate.Clear();
        MinSize.Clear();
        MaxSize.Clear();
        _folder = null;
        ChosenFolder.Visibility = Visibility.Collapsed;
        _updating = false;
        UpdateFilters();
    }

    private void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择搜索目录", Multiselect = false };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;

        _folder = picker.FolderName;
        ChosenFolder.Visibility = Visibility.Visible;
        if (Scopes.SelectedIndex == 4) UpdateFilters();
        else Scopes.SelectedIndex = 4;
    }

    private void OnOptionChanged(object sender, SelectionChangedEventArgs e) => UpdateFilters();
    private void OnInputChanged(object sender, TextChangedEventArgs e) => UpdateFilters();

    private void UpdateFilters()
    {
        if (_updating) return;

        string? scope = Scopes.SelectedIndex switch
        {
            1 => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            2 => DownloadsFolder(),
            3 => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            4 => _folder,
            _ => null
        };
        PathHint.Text = scope;
        PathHint.Visibility = Scopes.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;

        if (scope is { Length: 0 })
        {
            ShowError("找不到该目录，请重新选择。");
            return;
        }
        if (!TryDates(out var first, out var last))
        {
            ShowError("请按示例填写有效日期，结束日期不能早于起始日期。");
            return;
        }
        if (!TrySizes(out var min, out var max))
        {
            ShowError("请填写非负数，最大值不能小于最小值。");
            return;
        }

        string[]? extensions = Kinds.SelectedIndex switch
        {
            1 => [".doc", ".docx", ".docm", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx", ".pdf", ".txt",
                  ".csv", ".md", ".rtf", ".odt", ".ods", ".odp", ".wps", ".et", ".dps", ".ofd"],
            2 => [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".svg", ".ico", ".heic", ".heif", ".avif", ".psd", ".raw"],
            3 => [".mp4", ".mov", ".avi", ".mkv", ".webm", ".wmv", ".mpeg", ".mpg", ".flv", ".m4v", ".ts", ".rmvb", ".3gp"],
            4 => [".mp3", ".wav", ".aac", ".flac", ".ogg", ".m4a", ".wma", ".opus", ".ape", ".aiff"],
            5 => [".zip", ".7z", ".rar", ".tar", ".gz", ".bz2", ".xz", ".tgz", ".zst", ".cab"],
            _ => null
        };

        ErrorHint.Visibility = Visibility.Collapsed;
        ScopePath = scope;
        Advanced = scope is null && extensions is null && first is null && last is null && min is null && max is null
            ? null
            : new AdvancedSearchFilter
            {
                Extensions = extensions,
                ModifiedFromUtcTicks = first?.ToUniversalTime().Ticks,
                ModifiedBeforeUtcTicks = last?.AddDays(1).ToUniversalTime().Ticks,
                MinBytes = min,
                MaxBytes = max
            };
        FiltersChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowError(string message)
    {
        ErrorHint.Text = message + " 仍沿用上次有效条件。";
        ErrorHint.Visibility = Visibility.Visible;
    }

    private static string DownloadsFolder()
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        const string id = "{374DE290-123F-4565-9164-39C4925E467B}";
        return Registry.GetValue(key, id, null) as string
               ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private bool TryDates(out DateTime? first, out DateTime? last)
    {
        var today = DateTime.Today;
        _lastDate = today;
        (first, last) = Dates.SelectedIndex switch
        {
            1 => (today, today),
            2 => (today.AddDays(-1), today.AddDays(-1)),
            3 => (today.AddDays(-6), today),
            4 => (today.AddDays(-29), today),
            _ => ((DateTime?)null, (DateTime?)null)
        };
        return Dates.SelectedIndex != 5 ||
               (TryDate(FirstDate.Text, out first) && TryDate(LastDate.Text, out last)
                && !(last < first) && last != DateTime.MaxValue.Date);
    }

    private static bool TryDate(string text, out DateTime? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!DateTime.TryParseExact(text.Trim(), "yyyy-M-d", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal, out var date)) return false;
        value = date;
        return true;
    }

    private bool TrySizes(out long? min, out long? max)
    {
        (min, max) = Sizes.SelectedIndex switch
        {
            1 => ((long?)null, Megabyte - 1),
            2 => (Megabyte, 10 * Megabyte - 1),
            3 => (10 * Megabyte, 100 * Megabyte - 1),
            4 => (100 * Megabyte, (long?)null),
            _ => ((long?)null, (long?)null)
        };
        return Sizes.SelectedIndex != 5 ||
               (TryBytes(MinSize.Text, out min) && TryBytes(MaxSize.Text, out max) && !(max < min));
    }

    private static bool TryBytes(string text, out long? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!decimal.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var size)
            || size > long.MaxValue / (decimal)Megabyte) return false;
        value = (long)decimal.Round(size * Megabyte);
        return true;
    }
}
