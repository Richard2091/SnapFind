using System.Collections.ObjectModel;
using SnapFind.App.Services;
using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Settings;
using SnapFind.Protocol;
using Wpf.Ui.Controls;

namespace SnapFind.App.ViewModels;

public sealed record SortCategoryRow(
    ResultCategory Category,
    int Index,
    string DisplayName,
    string Description,
    SymbolRegular Symbol,
    bool CanMoveUp,
    bool CanMoveDown)
{
    public int Rank => Index + 1;
}

public sealed record SortRuleRow(
    SortCriterion Criterion,
    int Index,
    string DisplayName,
    string Description,
    SymbolRegular Symbol,
    string DirectionLabel,
    bool IsReversible,
    bool CanMoveUp,
    bool CanMoveDown)
{
    public int Rank => Index + 1;
    public string DirectionToolTip => IsReversible ? "点击切换排序方向" : "该规则的方向固定，不可切换";
}

public sealed record SortCategoryChip(ResultCategory Category, string DisplayName, string Description, SymbolRegular Symbol);
public sealed record SortRuleChip(SortCriterion Criterion, string DisplayName, string Description, SymbolRegular Symbol);

/// <summary>
/// "结果排序" page: type priority, file rules, and global sorting.
/// </summary>
public sealed partial class SettingsViewModel
{
    private string _sortShadowHint = string.Empty;
    private int _priorityGroupIndex;
    private int _ruleKindIndex;
    private string _rulePattern = string.Empty;
    private bool _savingExclusions;

    public ObservableCollection<SortCategoryRow> SortCategories { get; } = [];
    public ObservableCollection<SortCategoryChip> AvailableSortCategories { get; } = [];
    public ObservableCollection<SortRuleRow> SortRules { get; } = [];
    public ObservableCollection<SortRuleChip> AvailableSortRules { get; } = [];

    public bool HasSortCategories => SortCategories.Count > 0;
    public bool IsSortCategoriesEmpty => SortCategories.Count == 0;
    public bool HasAvailableSortCategories => AvailableSortCategories.Count > 0;
    public bool HasSortRules => SortRules.Count > 0;
    public bool IsSortRulesEmpty => SortRules.Count == 0;
    public bool HasAvailableSortRules => AvailableSortRules.Count > 0;

    public int PriorityGroupIndex
    {
        get => _priorityGroupIndex;
        set
        {
            if (value is < 0 or > 3 || value == _priorityGroupIndex) return;
            _priorityGroupIndex = value;
            OnPropertyChanged();
            RefreshPriorityRules();
        }
    }

    // The shared index policy is intentionally outside SortingSettings, including when resetting defaults.
    private FilePriority? PersonalPriority => PriorityGroupIndex switch
    {
        0 => FilePriority.High,
        1 => FilePriority.Normal,
        2 => FilePriority.Low,
        _ => null
    };

    public bool IsLowPriority => PersonalPriority == FilePriority.Low;
    public bool IsMachinePolicy => PersonalPriority is null;
    public bool CanEditPriorityRules => !_savingExclusions;
    public IReadOnlyList<FileRule> VisiblePriorityRules { get; private set; } = [];
    public bool NoPriorityRules => VisiblePriorityRules.Count == 0;
    public string HighLabel => $"高 · {CountPriority(FilePriority.High)}";
    public string NormalLabel => $"正常 · {CountPriority(FilePriority.Normal)}";
    public string LowLabel => $"不常用文件 · {CountPriority(FilePriority.Low)}";
    public string ExclusionsLabel => $"不索引 · {(IsMachinePolicy ? VisiblePriorityRules.Count : MachineExclusions.Current.Count)}";
    private int CountPriority(FilePriority priority) => _getSettings().Sorting.PriorityRules.Count(r => r.Priority == priority);

    public string PriorityHint => PersonalPriority switch
    {
        FilePriority.High => "匹配的结果排在同类型的其他结果之前。",
        FilePriority.Normal => "按正常顺序排列，可为不常用目录中的子目录设置例外。",
        FilePriority.Low => "匹配的结果仍能搜到，但排在同类型的其他结果之后。",
        _ => "所有用户 · 需要管理员权限。增删规则会改变这台电脑的共享索引。"
    };

    public bool DeprioritizeHiddenAndSystem
    {
        get => _getSettings().Sorting.DeprioritizeHiddenAndSystem;
        set
        {
            if (value != DeprioritizeHiddenAndSystem)
                UpdateSorting(_getSettings().Sorting with { DeprioritizeHiddenAndSystem = value });
        }
    }

    public int RuleKindIndex
    {
        get => _ruleKindIndex;
        set
        {
            if (value is not (0 or 1) || value == _ruleKindIndex) return;
            _ruleKindIndex = value;
            RulePattern = string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsFolderRule));
            OnPropertyChanged(nameof(RulePlaceholder));
        }
    }

    public bool IsFolderRule => RuleKindIndex == 0;
    public string RulePlaceholder => IsFolderRule ? @"文件夹路径，如 %USERPROFILE%\工作" : @"名称正则，如 \.tmp$";

    public string RulePattern
    {
        get => _rulePattern;
        set
        {
            if (_rulePattern == value) return;
            _rulePattern = value;
            OnPropertyChanged();
        }
    }

    public async Task AddPriorityRuleAsync()
    {
        if (_savingExclusions) return;
        string pattern = IsFolderRule ? RulePattern.Trim().Trim('"') : RulePattern;
        var rule = new FileRule(pattern, !IsFolderRule);
        if (!rule.TryNormalize(out FileRule normalized))
        {
            FeedbackMessage = IsFolderRule
                ? "请填写本地文件夹的完整路径，可使用 %USERPROFILE% 等环境变量"
                : "请检查正则表达式，最多 512 个字符，不支持环视或反向引用";
            return;
        }

        if (PersonalPriority is { } priority)
        {
            SortingSettings sorting = _getSettings().Sorting;
            // Normalize keeps the first equivalent path or expression, so re-adding a rule moves it here.
            var added = new PriorityRule(priority, pattern, rule.IsRegex);
            UpdateSorting(sorting with { PriorityRules = [added, .. sorting.PriorityRules] });
            FeedbackMessage = "已更新文件优先级";
        }
        else
        {
            MachineExclusions.Reload();
            IReadOnlyList<FileRule> current = MachineExclusions.Current;
            if (current.Any(r => r.IsRegex == rule.IsRegex &&
                string.Equals(r.Pattern, normalized.Pattern, rule.IsRegex ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)))
            {
                RefreshPriorityRules();
                FeedbackMessage = "这条不索引规则已存在";
                return;
            }
            if (!await SaveExclusionsAsync([normalized, .. current]).ConfigureAwait(true)) return;
        }

        RulePattern = string.Empty;
    }

    public async Task RemovePriorityRuleAsync(FileRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (_savingExclusions || !VisiblePriorityRules.Contains(rule)) return;
        if (PersonalPriority is { } priority)
        {
            SortingSettings sorting = _getSettings().Sorting;
            var removed = new PriorityRule(priority, rule.Pattern, rule.IsRegex);
            UpdateSorting(sorting with { PriorityRules = sorting.PriorityRules.Where(r => r != removed).ToArray() });
            FeedbackMessage = "已移除优先级规则";
        }
        else
        {
            MachineExclusions.Reload();
            await SaveExclusionsAsync(MachineExclusions.Current.Where(r => r != rule).ToArray()).ConfigureAwait(true);
        }
    }

    private async Task<bool> SaveExclusionsAsync(IReadOnlyList<FileRule> rules)
    {
        _savingExclusions = true;
        OnPropertyChanged(nameof(CanEditPriorityRules));
        try
        {
            string? error = await MachineExclusionEditor.SaveAsync(rules).ConfigureAwait(true);
            FeedbackMessage = error ?? "已为这台电脑的所有用户更新不索引规则";
            return error is null;
        }
        finally
        {
            _savingExclusions = false;
            OnPropertyChanged(nameof(CanEditPriorityRules));
            RefreshPriorityRules();
        }
    }

    private void RefreshPriorityRules()
    {
        VisiblePriorityRules = PersonalPriority is { } priority
            ? _getSettings().Sorting.PriorityRules.Where(r => r.Priority == priority)
                .Select(r => new FileRule(r.Pattern, r.IsRegex)).ToArray()
            : MachineExclusions.Current;
        OnPropertyChanged(nameof(VisiblePriorityRules));
        OnPropertyChanged(nameof(NoPriorityRules));
        OnPropertyChanged(nameof(HighLabel));
        OnPropertyChanged(nameof(NormalLabel));
        OnPropertyChanged(nameof(LowLabel));
        OnPropertyChanged(nameof(ExclusionsLabel));
        OnPropertyChanged(nameof(PriorityHint));
        OnPropertyChanged(nameof(IsLowPriority));
        OnPropertyChanged(nameof(IsMachinePolicy));
        OnPropertyChanged(nameof(DeprioritizeHiddenAndSystem));
    }

    public string SortShadowHint
    {
        get => _sortShadowHint;
        private set
        {
            if (_sortShadowHint != value)
            {
                _sortShadowHint = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSortShadowHint));
            }
        }
    }

    public bool HasSortShadowHint => !string.IsNullOrEmpty(_sortShadowHint);

    public void AddSortCategory(ResultCategory category)
    {
        SortingSettings s = _getSettings().Sorting;
        if (s.CategoryPriority.Contains(category)) return;

        UpdateSorting(s with { CategoryPriority = [.. s.CategoryPriority, category] });
        FeedbackMessage = $"已添加类型「{SortingDisplayCatalog.GetName(category)}」，拖动可调整优先级";
    }

    public void RemoveSortCategory(ResultCategory category)
    {
        SortingSettings s = _getSettings().Sorting;
        UpdateSorting(s with { CategoryPriority = s.CategoryPriority.Where(c => c != category).ToArray() });
        FeedbackMessage = $"已移除类型「{SortingDisplayCatalog.GetName(category)}」，其结果改按全局规则排序";
    }

    public void MoveSortCategory(int fromIndex, int toIndex)
    {
        SortingSettings s = _getSettings().Sorting;
        if (!TryMove(s.CategoryPriority, fromIndex, toIndex, out List<ResultCategory> moved)) return;

        UpdateSorting(s with { CategoryPriority = moved });
        FeedbackMessage = $"「{SortingDisplayCatalog.GetName(moved[toIndex])}」已调整为第 {toIndex + 1} 优先";
    }

    public void AddSortRule(SortCriterion criterion)
    {
        SortingSettings s = _getSettings().Sorting;
        if (s.UsesCriterion(criterion)) return;

        UpdateSorting(s with { GlobalRules = [.. s.GlobalRules, SortRule.Create(criterion)] });
        FeedbackMessage = $"已添加规则「{SortingDisplayCatalog.GetName(criterion)}」";
    }

    public void RemoveSortRule(SortCriterion criterion)
    {
        SortingSettings s = _getSettings().Sorting;
        UpdateSorting(s with { GlobalRules = s.GlobalRules.Where(r => r.Criterion != criterion).ToArray() });
        FeedbackMessage = $"已移除规则「{SortingDisplayCatalog.GetName(criterion)}」";
    }

    public void MoveSortRule(int fromIndex, int toIndex)
    {
        SortingSettings s = _getSettings().Sorting;
        if (!TryMove(s.GlobalRules, fromIndex, toIndex, out List<SortRule> moved)) return;

        UpdateSorting(s with { GlobalRules = moved });
        FeedbackMessage = $"「{SortingDisplayCatalog.GetName(moved[toIndex].Criterion)}」已调整为第 {toIndex + 1} 条规则";
    }

    public void ToggleSortRuleDirection(SortCriterion criterion)
    {
        if (!SortCatalog.IsReversible(criterion)) return;

        SortingSettings s = _getSettings().Sorting;
        SortRule[] rules = s.GlobalRules
            .Select(r => r.Criterion != criterion
                ? r
                : r with { Direction = r.Direction == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending })
            .ToArray();

        UpdateSorting(s with { GlobalRules = rules });
        SortRule updated = rules.First(r => r.Criterion == criterion);
        FeedbackMessage = $"「{SortingDisplayCatalog.GetName(criterion)}」改为{SortingDisplayCatalog.GetDirectionLabel(criterion, updated.Direction)}";
    }

    public void ResetSorting()
    {
        UpdateSorting(new SortingSettings());
        FeedbackMessage = "已恢复默认排序，应用程序排在最前，其次是文件夹";
    }

    private void UpdateSorting(SortingSettings sorting)
    {
        AppSettings current = _getSettings();
        _updateSettings(current with { Sorting = sorting.Normalize() });
        RefreshSorting();
    }

    private void RefreshSorting()
    {
        SortingSettings s = _getSettings().Sorting;

        SortCategories.Clear();
        for (int i = 0; i < s.CategoryPriority.Count; i++)
        {
            ResultCategory c = s.CategoryPriority[i];
            SortCategories.Add(new SortCategoryRow(
                c,
                i,
                SortingDisplayCatalog.GetName(c),
                SortingDisplayCatalog.GetDescription(c),
                SortingDisplayCatalog.GetSymbol(c),
                CanMoveUp: i > 0,
                CanMoveDown: i < s.CategoryPriority.Count - 1));
        }

        AvailableSortCategories.Clear();
        foreach (ResultCategory c in SortCatalog.AllCategories.Where(c => !s.CategoryPriority.Contains(c)))
        {
            AvailableSortCategories.Add(new SortCategoryChip(
                c,
                SortingDisplayCatalog.GetName(c),
                SortingDisplayCatalog.GetDescription(c),
                SortingDisplayCatalog.GetSymbol(c)));
        }

        SortRules.Clear();
        for (int i = 0; i < s.GlobalRules.Count; i++)
        {
            SortRule r = s.GlobalRules[i];
            SortRules.Add(new SortRuleRow(
                r.Criterion,
                i,
                SortingDisplayCatalog.GetName(r.Criterion),
                SortingDisplayCatalog.GetDescription(r.Criterion),
                SortingDisplayCatalog.GetSymbol(r.Criterion),
                SortingDisplayCatalog.GetDirectionLabel(r.Criterion, r.Direction),
                SortCatalog.IsReversible(r.Criterion),
                CanMoveUp: i > 0,
                CanMoveDown: i < s.GlobalRules.Count - 1));
        }

        AvailableSortRules.Clear();
        foreach (SortCriterion c in SortCatalog.AllCriteria.Where(c => !s.UsesCriterion(c)))
        {
            AvailableSortRules.Add(new SortRuleChip(
                c,
                SortingDisplayCatalog.GetName(c),
                SortingDisplayCatalog.GetDescription(c),
                SortingDisplayCatalog.GetSymbol(c)));
        }

        SortShadowHint = BuildShadowHint(s.GlobalRules);

        OnPropertyChanged(nameof(HasSortCategories));
        OnPropertyChanged(nameof(IsSortCategoriesEmpty));
        OnPropertyChanged(nameof(HasAvailableSortCategories));
        OnPropertyChanged(nameof(HasSortRules));
        OnPropertyChanged(nameof(IsSortRulesEmpty));
        OnPropertyChanged(nameof(HasAvailableSortRules));
        RefreshPriorityRules();
    }

    /// <summary>
    /// Near-continuous keys (score, timestamps) almost never tie, so any rule placed after them is effectively dead.
    /// </summary>
    private static string BuildShadowHint(IReadOnlyList<SortRule> rules)
    {
        for (int i = 0; i < rules.Count - 1; i++)
        {
            if (SortingDisplayCatalog.IsNearlyUnique(rules[i].Criterion))
            {
                string name = SortingDisplayCatalog.GetName(rules[i].Criterion);
                return $"「{name}」的取值几乎不会相同，排在它下方的规则基本不会生效；如需让下方规则起作用，请将「{name}」拖到更靠后的位置。";
            }
        }

        return string.Empty;
    }

    private static bool TryMove<T>(IReadOnlyList<T> source, int fromIndex, int toIndex, out List<T> moved)
    {
        moved = [.. source];
        if (fromIndex < 0 || fromIndex >= moved.Count || toIndex < 0 || toIndex >= moved.Count || fromIndex == toIndex)
        {
            return false;
        }

        T item = moved[fromIndex];
        moved.RemoveAt(fromIndex);
        moved.Insert(toIndex, item);
        return true;
    }
}

/// <summary>
/// Chinese display names, hints and icons for sorting categories and criteria.
/// </summary>
public static class SortingDisplayCatalog
{
    public static string GetName(ResultCategory category) => category switch
    {
        ResultCategory.Application => "应用程序",
        ResultCategory.Folder => "文件夹",
        ResultCategory.File => "文件（全部）",
        ResultCategory.Document => "文档",
        ResultCategory.Image => "图片",
        ResultCategory.Video => "视频",
        ResultCategory.Audio => "音频",
        ResultCategory.Archive => "压缩包",
        ResultCategory.Executable => "可执行程序",
        ResultCategory.Code => "代码与配置",
        _ => category.ToString()
    };

    public static string GetDescription(ResultCategory category) => category switch
    {
        ResultCategory.Application => "开始菜单中已安装的应用与快捷方式",
        ResultCategory.Folder => "本地磁盘上的目录",
        ResultCategory.File => "所有文件；单独添加的细分类型按各自位置排序",
        ResultCategory.Document => "doc / pdf / txt / md / xls / ppt / wps 等",
        ResultCategory.Image => "png / jpg / gif / webp / svg / psd 等",
        ResultCategory.Video => "mp4 / mkv / mov / avi / webm 等",
        ResultCategory.Audio => "mp3 / flac / wav / m4a / aac 等",
        ResultCategory.Archive => "zip / rar / 7z / tar / gz / iso 等",
        ResultCategory.Executable => "exe / msi / bat / cmd / ps1 等",
        ResultCategory.Code => "cs / js / ts / py / json / xml / yaml 等",
        _ => string.Empty
    };

    public static SymbolRegular GetSymbol(ResultCategory category) => category switch
    {
        ResultCategory.Application => SymbolRegular.Apps24,
        ResultCategory.Folder => SymbolRegular.Folder24,
        ResultCategory.File => SymbolRegular.DocumentOnePage24,
        ResultCategory.Document => SymbolRegular.DocumentText24,
        ResultCategory.Image => SymbolRegular.Image24,
        ResultCategory.Video => SymbolRegular.Video24,
        ResultCategory.Audio => SymbolRegular.MusicNote224,
        ResultCategory.Archive => SymbolRegular.FolderZip24,
        ResultCategory.Executable => SymbolRegular.WindowConsole20,
        ResultCategory.Code => SymbolRegular.Code24,
        _ => SymbolRegular.Document24
    };

    public static string GetName(SortCriterion criterion) => criterion switch
    {
        SortCriterion.SmartScore => "综合相关度",
        SortCriterion.MatchQuality => "匹配程度",
        SortCriterion.UsageFrequency => "使用频率",
        SortCriterion.RecentlyUsed => "最近使用",
        SortCriterion.ModifiedTime => "修改时间",
        SortCriterion.Name => "名称",
        SortCriterion.PathDepth => "路径层级",
        _ => criterion.ToString()
    };

    public static string GetDescription(SortCriterion criterion) => criterion switch
    {
        SortCriterion.SmartScore => "默认算法：关键词匹配度 + 使用次数与时间衰减加权",
        SortCriterion.MatchQuality => "完全匹配 › 开头匹配 › 包含关键词 › 拼音与模糊匹配",
        SortCriterion.UsageFrequency => "通过 SnapFind 打开的累计次数",
        SortCriterion.RecentlyUsed => "最后一次通过 SnapFind 打开的时间，未打开过的始终排在最后",
        SortCriterion.ModifiedTime => "文件或文件夹的最后修改时间，读取超时的项排在最后",
        SortCriterion.Name => "按名称自然排序，数字按数值大小比较（file2 在 file10 之前）",
        SortCriterion.PathDepth => "所在目录的嵌套层级",
        _ => string.Empty
    };

    public static SymbolRegular GetSymbol(SortCriterion criterion) => criterion switch
    {
        SortCriterion.SmartScore => SymbolRegular.Sparkle24,
        SortCriterion.MatchQuality => SymbolRegular.TargetArrow24,
        SortCriterion.UsageFrequency => SymbolRegular.DataBarVertical24,
        SortCriterion.RecentlyUsed => SymbolRegular.History24,
        SortCriterion.ModifiedTime => SymbolRegular.CalendarEdit24,
        SortCriterion.Name => SymbolRegular.TextSortAscending24,
        SortCriterion.PathDepth => SymbolRegular.FolderArrowRight24,
        _ => SymbolRegular.ArrowSort24
    };

    public static string GetDirectionLabel(SortCriterion criterion, SortDirection direction)
    {
        bool desc = direction == SortDirection.Descending;
        return criterion switch
        {
            SortCriterion.SmartScore => "高分优先",
            SortCriterion.MatchQuality => "精确优先",
            SortCriterion.UsageFrequency => desc ? "次数多优先" : "次数少优先",
            SortCriterion.RecentlyUsed => desc ? "最近优先" : "最早优先",
            SortCriterion.ModifiedTime => desc ? "最新优先" : "最旧优先",
            SortCriterion.Name => desc ? "Z → A" : "A → Z",
            SortCriterion.PathDepth => desc ? "深层优先" : "浅层优先",
            _ => desc ? "降序" : "升序"
        };
    }

    public static bool IsNearlyUnique(SortCriterion criterion)
        => criterion is SortCriterion.SmartScore or SortCriterion.RecentlyUsed or SortCriterion.ModifiedTime;
}
