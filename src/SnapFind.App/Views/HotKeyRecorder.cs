using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SnapFind.Platform.Win32;

namespace SnapFind.App.Views;

/// <summary>只在输入框正在录制时接收当前窗口输入，离开时一次性提交。</summary>
public sealed class HotKeyRecorder : TextBox
{
    private Window? _owner;
    private string? _candidate;
    private string? _error;
    public event Action<bool>? RecordingChanged;
    public event Action<string>? Committed;
    public event Action<string>? Feedback;

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(HotKeyRecorder), new PropertyMetadata(string.Empty,
            (sender, _) =>
            {
                var box = (HotKeyRecorder)sender;
                if (!box.IsRecording) box.Text = box.Value;
            }));

    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public bool IsRecording => _owner is not null;

    public HotKeyRecorder()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        ContextMenu = null;
        InputMethod.SetIsInputMethodEnabled(this, false);
        IsVisibleChanged += (_, _) => { if (!IsVisible) Finish(); };
        Unloaded += (_, _) => Finish();
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (IsKeyboardFocused) Begin();
        e.Handled = true;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        // 切回窗口时系统会自动恢复上次焦点，不能因此重新进入录制。
        if (e.OldFocus is not null && Keyboard.IsKeyDown(Key.Tab)) Begin();
    }

    private void Begin()
    {
        if (IsRecording || !IsVisible || Window.GetWindow(this) is not { } owner) return;
        _owner = owner;
        _candidate = _error = null;
        Text = "请按下组合键";
        owner.PreviewMouseDown += OnOwnerMouseDown;
        owner.Deactivated += OnDeactivated;
        RecordingChanged?.Invoke(true);
    }

    private void OnOwnerMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsMouseOver) return;
        Finish();
        if (IsKeyboardFocused) Keyboard.ClearFocus();
    }

    private void OnDeactivated(object? sender, EventArgs e) => Finish();

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        Finish();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab)
        {
            Finish();
            base.OnPreviewKeyDown(e);
            return;
        }

        if (key == Key.Escape)
        {
            Finish(cancel: true);
            Keyboard.ClearFocus();
            e.Handled = true;
            return;
        }

        if (!IsRecording) Begin();
        e.Handled = true;
        if (e.IsRepeat || !IsRecording) return;
        ModifierKeys mods = Keyboard.Modifiers;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin)
        {
            if (_candidate is null) Text = GlobalHotKeyHost.FormatModifiers(mods) + "…";
            return;
        }

        if (GlobalHotKeyHost.TryFormat(mods, key, out string label))
        {
            PreviewCombination(label);
        }
        else
        {
            _candidate = null;
            _error = mods == ModifierKeys.None ? "请同时按住修饰键" : "此组合不可用，请重试";
            Text = _error;
        }
    }

    internal void PreviewCombination(string label)
    {
        if (!IsRecording) return;
        _error = null;
        Text = _candidate = label;
    }

    internal void Finish(bool cancel = false)
    {
        if (_owner is not { } owner) return;
        _owner = null;
        owner.PreviewMouseDown -= OnOwnerMouseDown;
        owner.Deactivated -= OnDeactivated;
        RecordingChanged?.Invoke(false);
        if (!cancel)
        {
            if (_candidate is { } label) Committed?.Invoke(label);
            else Feedback?.Invoke(_error ?? "未录到完整组合，已保留原快捷键");
        }
        Text = Value;
        Select(0, 0);
    }
}
