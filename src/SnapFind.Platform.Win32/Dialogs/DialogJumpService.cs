using System.Windows.Automation;
using SnapFind.Platform.Win32.Threading;

namespace SnapFind.Platform.Win32.Dialogs;

public enum DialogJumpStatus
{
    SucceededTier1 = 0,
    SucceededTier2Uia = 1,
    UipiFallbackCopyPath = 2,
    TimeoutFallbackCopyPath = 3
}

public sealed record DialogJumpResult(
    DialogJumpStatus Status,
    string TargetDirectory,
    string? PreservedFilename,
    string Message);

/// <summary>
/// Zero-DLL-injection 3-tier file dialog directory jump service preserving filename and clipboard.
/// </summary>
public sealed class DialogJumpService
{
    private readonly StaWorkerQueue _staWorker;

    public DialogJumpService(StaWorkerQueue staWorker)
    {
        _staWorker = staWorker;
    }

    public static bool ShouldPreserveFilename(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return !text.Contains('\\') && !text.Contains('/');
    }

    public static bool IsAddressBarAutomationId(string? automationId)
        => string.Equals(automationId, "41477", StringComparison.Ordinal);

    public async Task<DialogJumpResult> JumpToDirectoryAsync(
        nint dialogHwnd,
        string targetDir,
        CancellationToken cancellationToken = default)
        => await JumpToTargetAsync(dialogHwnd, targetDir, isDir: true, FileDialogKind.SaveFile, cancellationToken)
            .ConfigureAwait(false);

    internal static bool IsConfirmationTarget(bool isDir, FileDialogKind kind)
        => isDir ? kind == FileDialogKind.PickFolder : kind == FileDialogKind.OpenFile;

    /// <summary>Only explicit confirmation of a file to open or folder to pick may press IDOK.</summary>
    public async Task<DialogJumpResult> ConfirmTargetAsync(
        nint dialogHwnd,
        string targetPath,
        bool isDir,
        FileDialogKind dialogKind,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfirmationTarget(isDir, dialogKind))
        {
            return await JumpToTargetAsync(dialogHwnd, targetPath, isDir, dialogKind, cancellationToken)
                .ConfigureAwait(false);
        }

        if (dialogHwnd == 0 || string.IsNullOrWhiteSpace(targetPath) || !System.IO.Path.IsPathFullyQualified(targetPath))
        {
            return new DialogJumpResult(DialogJumpStatus.TimeoutFallbackCopyPath, targetPath, null, "无效的目标对话框或路径");
        }

        string path = isDir ? System.IO.Path.TrimEndingDirectorySeparator(targetPath) : targetPath;
        string directory = isDir ? path : System.IO.Path.GetDirectoryName(path) ?? path;
        string? name = isDir ? null : System.IO.Path.GetFileName(path);
        long started = Environment.TickCount64;
        try
        {
            // The STA can outlive InvokeAsync's timeout. It may prepare the edit, but only a
            // successful await can dispatch the single click to the verified dialog button.
            (bool elevated, nint button) = await _staWorker.InvokeAsync(
                () => Win32Native.IsProcessElevated(dialogHwnd)
                    ? (true, nint.Zero)
                    : (false, PrepareConfirmation(dialogHwnd, path, dialogKind, started, cancellationToken)),
                StaWorkerQueue.DefaultTimeout,
                "DialogJumpService.Confirm",
                cancellationToken).ConfigureAwait(false);

            if (elevated)
            {
                return ElevatedFallback(dialogHwnd, directory, name);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (button != 0 && Win32Native.GetForegroundWindow() == dialogHwnd &&
                Win32Native.GetDlgItem(dialogHwnd, 1) == button && Win32Native.IsWindowEnabled(button) &&
                Environment.TickCount64 - started < StaWorkerQueue.DefaultTimeout.TotalMilliseconds &&
                Win32Native.PostMessageW(button, Win32Native.BmClick, 0, 0))
            {
                return new DialogJumpResult(DialogJumpStatus.SucceededTier1, directory, name, $"已提交 {path}");
            }

            _staWorker.RecordDegradation("DIALOG_CONFIRM_FALLBACK", $"Could not confirm HWND=0x{dialogHwnd:X}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _staWorker.RecordDegradation("DIALOG_CONFIRM_ERR", ex.Message);
        }

        return new DialogJumpResult(DialogJumpStatus.TimeoutFallbackCopyPath, directory, name, "无法直接确认，已复制目标路径");
    }

    private static nint PrepareConfirmation(
        nint dialogHwnd, string path, FileDialogKind kind, long started, CancellationToken cancellationToken)
    {
        if (!FileDialogTracker.IsFileDialogWindow(dialogHwnd) || !Win32Native.IsWindowEnabled(dialogHwnd))
        {
            return 0;
        }

        nint button = Win32Native.GetDlgItem(dialogHwnd, 1);
        if (!Win32Native.IsWindowVisible(button) || Win32Native.GetWindowClassName(button) != "Button" ||
            !FileDialogTracker.CanConfirmSelection(kind, Win32Native.GetWindowTextTimeout(dialogHwnd, 40),
                Win32Native.GetWindowTextTimeout(button, 40)))
        {
            return 0;
        }

        // Only use the common dialog's filename controls (cmb13 / edt1), never the address
        // bar, search field or an arbitrary Edit. An absolute path avoids a navigation race.
        nint combo = Win32Native.GetDlgItem(dialogHwnd, FileDialogTracker.FileNameComboId);
        nint edit = combo != 0
            ? FindFirstDescendantByClass(combo, "Edit")
            : Win32Native.GetDlgItem(dialogHwnd, FileDialogTracker.FileNameEditId);
        if (Win32Native.GetWindowClassName(edit) != "Edit" || !Win32Native.IsWindowVisible(edit) ||
            !Win32Native.IsWindowEnabled(edit) || cancellationToken.IsCancellationRequested ||
            Environment.TickCount64 - started >= StaWorkerQueue.DefaultTimeout.TotalMilliseconds)
        {
            return 0;
        }

        nint foreground = Win32Native.GetForegroundWindow();
        if (foreground != dialogHwnd)
        {
            _ = Win32Native.GetWindowThreadProcessId(foreground, out uint pid);
            if (pid != Environment.ProcessId || !DwmBackdropHelper.ForceActivateWindow(dialogHwnd))
            {
                return 0;
            }
        }

        return TrySetAndVerifyEdit(edit, path) ? button : 0;
    }

    public async Task<DialogJumpResult> JumpToTargetAsync(
        nint dialogHwnd,
        string targetPath,
        bool isDir,
        FileDialogKind dialogKind,
        CancellationToken cancellationToken = default)
    {
        if (dialogHwnd == 0 || string.IsNullOrWhiteSpace(targetPath))
        {
            return new DialogJumpResult(DialogJumpStatus.TimeoutFallbackCopyPath, targetPath, null, "无效的目标对话框");
        }

        string trimmed = targetPath.Trim();
        string targetDir;
        string? fileToSelect = null;

        if (isDir)
        {
            targetDir = trimmed;
        }
        else
        {
            targetDir = System.IO.Path.GetDirectoryName(trimmed) ?? trimmed;
            if (dialogKind == FileDialogKind.OpenFile)
            {
                string candidateName = System.IO.Path.GetFileName(trimmed);
                if (ShouldPreserveFilename(candidateName))
                {
                    fileToSelect = candidateName;
                }
            }
        }

        string normalizedDir = targetDir;
        if (normalizedDir.Length == 2 && normalizedDir[1] == ':')
        {
            normalizedDir += "\\";
        }

        try
        {
            return await _staWorker.InvokeAsync(
                () => ExecuteJumpSta(dialogHwnd, normalizedDir, fileToSelect),
                StaWorkerQueue.DefaultTimeout,
                "DialogJumpService.Jump",
                cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return new DialogJumpResult(
                DialogJumpStatus.TimeoutFallbackCopyPath,
                normalizedDir,
                fileToSelect,
                "跳转超时 (400ms)，已复制目标路径");
        }
        catch (Exception ex)
        {
            _staWorker.RecordDegradation("DIALOG_JUMP_ERR", ex.Message);
            return new DialogJumpResult(
                DialogJumpStatus.TimeoutFallbackCopyPath,
                normalizedDir,
                fileToSelect,
                "当前窗口不支持自动跳转（已复制路径）");
        }
    }

    private DialogJumpResult ElevatedFallback(nint dialogHwnd, string targetDir, string? fileToSelect)
    {
        _staWorker.RecordDegradation("UIPI_BLOCKED", $"Elevated dialog HWND=0x{dialogHwnd:X}");
        return new DialogJumpResult(
            DialogJumpStatus.UipiFallbackCopyPath,
            targetDir,
            fileToSelect,
            "管理员权限窗口受 UIPI 保护（已复制路径）");
    }

    private DialogJumpResult ExecuteJumpSta(nint dialogHwnd, string targetDir, string? fileToSelect)
    {
        if (Win32Native.IsProcessElevated(dialogHwnd))
        {
            return ElevatedFallback(dialogHwnd, targetDir, fileToSelect);
        }

        nint addressBand = FindFirstDescendantByClass(dialogHwnd, "Address Band Root");
        bool isModernDialog = addressBand != 0 || FindFirstDescendantByClass(dialogHwnd, "DirectUIHWND") != 0;

        if (isModernDialog)
        {
            // Strictly navigate modern IFileDialog via the Address Bar ONLY so File Name Edit (1001/1148)
            // is never submitted with VK_RETURN (which triggers Save/Confirm).
            _ = DwmBackdropHelper.ForceActivateWindow(dialogHwnd);

            bool jumpedTier1 = TryJumpModernAddressBar(addressBand, targetDir);
            bool jumpedTier2 = !jumpedTier1 && TryTier2UiaAddressBarJump(dialogHwnd, targetDir);
            if (jumpedTier1 || jumpedTier2)
            {
                string? appliedFile = null;
                if (!string.IsNullOrEmpty(fileToSelect))
                {
                    appliedFile = TryFillOpenFileNameOnly(dialogHwnd, addressBand, fileToSelect) ? fileToSelect : null;
                }

                string msg = appliedFile is not null
                    ? $"已定位并填入 {appliedFile}"
                    : $"已跳转至 {targetDir}";

                return new DialogJumpResult(
                    jumpedTier1 ? DialogJumpStatus.SucceededTier1 : DialogJumpStatus.SucceededTier2Uia,
                    targetDir,
                    appliedFile,
                    msg);
            }

            _staWorker.RecordDegradation("DIALOG_JUMP_FALLBACK", $"Modern Address Bar jump failed for HWND=0x{dialogHwnd:X}");
            return new DialogJumpResult(
                DialogJumpStatus.TimeoutFallbackCopyPath,
                targetDir,
                fileToSelect,
                "未定位到地址栏，已复制目标路径");
        }

        // Legacy pre-Vista #32770 fallback (preserves user filename safely)
        nint legacyEdit = FindLegacyFileNameEditControl(dialogHwnd);
        string? originalName = null;
        if (legacyEdit != 0 && string.IsNullOrEmpty(fileToSelect))
        {
            string currentText = Win32Native.GetWindowTextTimeout(legacyEdit, 80);
            if (ShouldPreserveFilename(currentText))
            {
                originalName = currentText;
            }
        }

        if (legacyEdit != 0)
        {
            string navValue = targetDir.EndsWith('\\') ? targetDir : targetDir + "\\";
            if (SetEditAndSubmit(legacyEdit, navValue))
            {
                WaitForLegacyNavigationCompletion(legacyEdit, navValue);
                string? targetName = !string.IsNullOrEmpty(fileToSelect) ? fileToSelect : originalName;
                RestoreOriginalFilename(legacyEdit, targetName);
                return new DialogJumpResult(
                    DialogJumpStatus.SucceededTier1,
                    targetDir,
                    targetName,
                    !string.IsNullOrEmpty(fileToSelect) ? $"已定位并填入 {fileToSelect}" : $"已跳转至 {targetDir}");
            }
        }

        _staWorker.RecordDegradation("DIALOG_JUMP_FALLBACK", $"Legacy #32770 jump failed for HWND=0x{dialogHwnd:X}");
        return new DialogJumpResult(
            DialogJumpStatus.TimeoutFallbackCopyPath,
            targetDir,
            originalName,
            "当前窗口不支持自动跳转（已复制路径）");
    }

    private static bool TryFillOpenFileNameOnly(nint dialogHwnd, nint addressBand, string fileName)
    {
        nint fileEdit = FindFileNameEditExcludingAddressBand(dialogHwnd, addressBand);
        if (fileEdit == 0)
        {
            return false;
        }

        // Set text ONLY without posting VK_RETURN so the user explicitly confirms Open/Upload.
        nint res = Win32Native.SendMessageTimeoutW(
            fileEdit,
            Win32Native.WmSetText,
            0,
            fileName,
            Win32Native.SmtoAbortIfHung,
            120,
            out _);
        return res != 0;
    }

    private static nint FindFileNameEditExcludingAddressBand(nint dialogHwnd, nint addressBand)
    {
        // Exclude every child living inside Address Band Root so we never touch the Address Bar.
        HashSet<nint> excluded = addressBand != 0
            ? [addressBand, .. EnumerateDescendantWindows(addressBand)]
            : [];

        nint item1148 = Win32Native.GetDlgItem(dialogHwnd, FileDialogTracker.FileNameComboId);
        if (item1148 != 0 && !excluded.Contains(item1148))
        {
            nint edit = FindFirstDescendantByClass(item1148, "Edit");
            if (edit != 0 && !excluded.Contains(edit))
            {
                return edit;
            }
        }

        foreach (nint child in EnumerateDescendantWindows(dialogHwnd))
        {
            if (excluded.Contains(child)) continue;
            if (!string.Equals(Win32Native.GetWindowClassName(child), "ComboBoxEx32", StringComparison.Ordinal))
            {
                continue;
            }

            nint edit = FindFirstDescendantByClass(child, "Edit");
            if (edit != 0 && !excluded.Contains(edit))
            {
                return edit;
            }
        }

        return Win32Native.FindWindowExW(dialogHwnd, 0, "Edit", null);
    }

    private static bool TryJumpModernAddressBar(nint addressBand, string targetDir)
    {
        if (addressBand == 0)
        {
            return false;
        }

        nint addrEdit = FindFirstDescendantByClass(addressBand, "Edit");
        if (addrEdit == 0 || !Win32Native.IsWindowVisible(addrEdit))
        {
            // Activate Breadcrumb bar into editable mode by clicking its right-hand empty region.
            nint breadcrumbParent = FindFirstDescendantByClass(addressBand, "Breadcrumb Parent");
            nint toolbarRoot = breadcrumbParent != 0 ? breadcrumbParent : addressBand;
            nint toolbar = FindFirstDescendantByClass(toolbarRoot, "ToolbarWindow32");

            if (toolbar != 0 && Win32Native.GetWindowRect(toolbar, out Win32Native.Rect rc))
            {
                int width = Math.Max(16, rc.Right - rc.Left);
                int height = Math.Max(16, rc.Bottom - rc.Top);
                int clickX = Math.Max(4, width - 12);
                int clickY = Math.Max(4, height / 2);
                nint lParam = (clickY << 16) | (clickX & 0xFFFF);

                _ = Win32Native.PostMessageW(toolbar, Win32Native.WmLButtonDown, Win32Native.MkLButton, lParam);
                _ = Win32Native.PostMessageW(toolbar, Win32Native.WmLButtonUp, 0, lParam);

                for (int i = 0; i < 24; i++)
                {
                    Thread.Sleep(5);
                    addrEdit = FindFirstDescendantByClass(addressBand, "Edit");
                    if (addrEdit != 0 && Win32Native.IsWindowVisible(addrEdit))
                    {
                        break;
                    }
                }
            }
        }

        if (addrEdit == 0 || !Win32Native.IsWindowVisible(addrEdit))
        {
            return false;
        }

        nint res = Win32Native.SendMessageTimeoutW(
            addrEdit,
            Win32Native.WmSetText,
            0,
            targetDir,
            Win32Native.SmtoAbortIfHung,
            120,
            out _);
        if (res == 0)
        {
            return false;
        }

        _ = Win32Native.PostMessageW(addrEdit, Win32Native.WmKeyDown, Win32Native.VkReturn, 0x001C0001);
        _ = Win32Native.PostMessageW(addrEdit, Win32Native.WmKeyUp, Win32Native.VkReturn, unchecked((nint)0xC01C0001u));

        for (int i = 0; i < 15; i++)
        {
            Thread.Sleep(10);
            if (!Win32Native.IsWindowVisible(addrEdit))
            {
                break;
            }
        }

        return true;
    }

    private static bool TryTier2UiaAddressBarJump(nint dialogHwnd, string targetDir)
    {
        try
        {
            AutomationElement root = AutomationElement.FromHandle(dialogHwnd);
            if (root is null) return false;

            var editCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
            AutomationElementCollection edits = root.FindAll(TreeScope.Descendants, editCond);
            AutomationElement? addressElement = null;

            foreach (AutomationElement el in edits)
            {
                string autoId = el.Current.AutomationId ?? string.Empty;
                if (IsAddressBarAutomationId(autoId))
                {
                    addressElement = el;
                    break;
                }
            }

            if (addressElement is null)
            {
                return false;
            }

            if (addressElement.TryGetCurrentPattern(ValuePattern.Pattern, out object patternObj) &&
                patternObj is ValuePattern vp &&
                !vp.Current.IsReadOnly)
            {
                vp.SetValue(targetDir);
                nint hwnd = new(addressElement.Current.NativeWindowHandle);
                if (hwnd != 0)
                {
                    _ = Win32Native.PostMessageW(hwnd, Win32Native.WmKeyDown, Win32Native.VkReturn, 0x001C0001);
                    _ = Win32Native.PostMessageW(hwnd, Win32Native.WmKeyUp, Win32Native.VkReturn, unchecked((nint)0xC01C0001u));
                }

                for (int i = 0; i < 15; i++)
                {
                    Thread.Sleep(10);
                    if (hwnd != 0 && !Win32Native.IsWindowVisible(hwnd))
                    {
                        break;
                    }
                }

                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool TrySetAndVerifyEdit(nint editHwnd, string text)
    {
        nint res = Win32Native.SendMessageTimeoutW(
            editHwnd,
            Win32Native.WmSetText,
            0,
            text,
            Win32Native.SmtoAbortIfHung,
            120,
            out nuint accepted);
        return res != 0 && accepted != 0 && Win32Native.GetWindowTextTimeout(editHwnd, 40) == text;
    }

    private static bool SetEditAndSubmit(nint editHwnd, string text)
    {
        if (!TrySetAndVerifyEdit(editHwnd, text)) return false;

        _ = Win32Native.PostMessageW(editHwnd, Win32Native.WmKeyDown, Win32Native.VkReturn, 0x001C0001);
        _ = Win32Native.PostMessageW(editHwnd, Win32Native.WmKeyUp, Win32Native.VkReturn, unchecked((nint)0xC01C0001u));
        return true;
    }

    private static void WaitForLegacyNavigationCompletion(nint fileNameEdit, string submittedValue)
    {
        for (int i = 0; i < 15; i++)
        {
            Thread.Sleep(10);
            if (fileNameEdit != 0)
            {
                string fnText = Win32Native.GetWindowTextTimeout(fileNameEdit, 40);
                if (!string.Equals(fnText, submittedValue, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }
    }

    private static void RestoreOriginalFilename(nint fileNameEdit, string? originalName)
    {
        if (fileNameEdit != 0 && !string.IsNullOrEmpty(originalName))
        {
            _ = Win32Native.SendMessageTimeoutW(
                fileNameEdit,
                Win32Native.WmSetText,
                0,
                originalName,
                Win32Native.SmtoAbortIfHung,
                100,
                out _);
        }
    }

    private static nint FindLegacyFileNameEditControl(nint dialogHwnd)
    {
        nint comboEx = Win32Native.FindWindowExW(dialogHwnd, 0, "ComboBoxEx32", null);
        if (comboEx != 0)
        {
            nint combo = Win32Native.FindWindowExW(comboEx, 0, "ComboBox", null);
            if (combo != 0)
            {
                nint edit = Win32Native.FindWindowExW(combo, 0, "Edit", null);
                if (edit != 0) return edit;
            }
        }

        return Win32Native.FindWindowExW(dialogHwnd, 0, "Edit", null);
    }

    private static nint FindFirstDescendantByClass(nint rootHwnd, string className)
    {
        if (rootHwnd == 0)
        {
            return 0;
        }

        foreach (nint child in EnumerateDescendantWindows(rootHwnd))
        {
            if (string.Equals(Win32Native.GetWindowClassName(child), className, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return 0;
    }

    private static List<nint> EnumerateDescendantWindows(nint rootHwnd)
    {
        var results = new List<nint>(32);
        if (rootHwnd == 0)
        {
            return results;
        }

        _ = Win32Native.EnumChildWindows(
            rootHwnd,
            (hwnd, _) =>
            {
                results.Add(hwnd);
                return true;
            },
            0);

        return results;
    }
}
