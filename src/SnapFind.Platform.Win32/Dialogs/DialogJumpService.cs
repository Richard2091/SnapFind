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

    public async Task<DialogJumpResult> JumpToDirectoryAsync(
        nint dialogHwnd,
        string targetDir,
        CancellationToken cancellationToken = default)
    {
        if (dialogHwnd == 0 || string.IsNullOrWhiteSpace(targetDir))
        {
            return new DialogJumpResult(DialogJumpStatus.TimeoutFallbackCopyPath, targetDir, null, "无效的目标对话框");
        }

        string normalizedDir = targetDir.Trim();
        if (normalizedDir.Length == 2 && normalizedDir[1] == ':')
        {
            normalizedDir += "\\";
        }

        try
        {
            return await _staWorker.InvokeAsync(
                () => ExecuteJumpSta(dialogHwnd, normalizedDir),
                StaWorkerQueue.DefaultTimeout,
                "DialogJumpService.Jump",
                cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return new DialogJumpResult(
                DialogJumpStatus.TimeoutFallbackCopyPath,
                normalizedDir,
                null,
                "跳转超时 (400ms)，已复制目标路径");
        }
        catch (Exception ex)
        {
            _staWorker.RecordDegradation("DIALOG_JUMP_ERR", ex.Message);
            return new DialogJumpResult(
                DialogJumpStatus.TimeoutFallbackCopyPath,
                normalizedDir,
                null,
                "当前窗口不支持自动跳转（已复制路径）");
        }
    }

    private DialogJumpResult ExecuteJumpSta(nint dialogHwnd, string targetDir)
    {
        if (Win32Native.IsProcessElevated(dialogHwnd))
        {
            _staWorker.RecordDegradation("UIPI_BLOCKED", $"Elevated dialog HWND=0x{dialogHwnd:X}");
            return new DialogJumpResult(
                DialogJumpStatus.UipiFallbackCopyPath,
                targetDir,
                null,
                "管理员权限窗口受 UIPI 保护（已复制路径）");
        }

        // Step 0: Find File Name Edit control & preserve user's filename if it contains no path separators.
        nint fileNameEdit = FindFileNameEditControl(dialogHwnd);
        string? originalName = null;
        if (fileNameEdit != 0)
        {
            string currentText = Win32Native.GetWindowTextTimeout(fileNameEdit, 80);
            if (ShouldPreserveFilename(currentText))
            {
                originalName = currentText;
            }
        }

        // Tier 1: Fast Win32 control message path (< 30 ms typical)
        if (TryTier1Win32Jump(dialogHwnd, fileNameEdit, targetDir, originalName))
        {
            return new DialogJumpResult(
                DialogJumpStatus.SucceededTier1,
                targetDir,
                originalName,
                $"已跳转至 {targetDir}");
        }

        // Tier 2: UI Automation ValuePattern fallback (< 400 ms)
        if (TryTier2UiaJump(dialogHwnd, fileNameEdit, targetDir, originalName))
        {
            return new DialogJumpResult(
                DialogJumpStatus.SucceededTier2Uia,
                targetDir,
                originalName,
                $"已跳转至 {targetDir} (UIA)");
        }

        _staWorker.RecordDegradation("DIALOG_JUMP_FALLBACK", $"Tier 1 & 2 failed for HWND=0x{dialogHwnd:X}");
        return new DialogJumpResult(
            DialogJumpStatus.TimeoutFallbackCopyPath,
            targetDir,
            originalName,
            "当前窗口不支持自动跳转（已复制路径）");
    }

    private static bool TryTier1Win32Jump(nint dialogHwnd, nint fileNameEdit, string targetDir, string? originalName)
    {
        // Prefer Address Bar Edit when available so "Select Folder" (FOS_PICKFOLDERS) never closes prematurely.
        nint addressEdit = FindAddressBarEdit(dialogHwnd);
        if (addressEdit != 0 && SetEditAndSubmit(addressEdit, targetDir))
        {
            WaitForNavigationCompletion(addressEdit, fileNameEdit, targetDir);
            RestoreOriginalFilename(fileNameEdit, originalName);
            return true;
        }

        if (fileNameEdit != 0)
        {
            string navValue = targetDir.EndsWith('\\') ? targetDir : targetDir + "\\";
            if (SetEditAndSubmit(fileNameEdit, navValue))
            {
                WaitForNavigationCompletion(0, fileNameEdit, navValue);
                RestoreOriginalFilename(fileNameEdit, originalName);
                return true;
            }
        }

        return false;
    }

    private static bool TryTier2UiaJump(nint dialogHwnd, nint fileNameEdit, string targetDir, string? originalName)
    {
        try
        {
            AutomationElement root = AutomationElement.FromHandle(dialogHwnd);
            if (root is null) return false;

            var editCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
            AutomationElementCollection edits = root.FindAll(TreeScope.Descendants, editCond);
            AutomationElement? targetEdit = null;

            foreach (AutomationElement el in edits)
            {
                string autoId = el.Current.AutomationId ?? string.Empty;
                // IFileDialog Address Bar or classic File Name Edit (1148 / 1001)
                if (autoId is "41477" or "1001" or "1148")
                {
                    targetEdit = el;
                    break;
                }
            }

            targetEdit ??= edits.Count > 0 ? edits[0] : null;
            if (targetEdit is null) return false;

            if (targetEdit.TryGetCurrentPattern(ValuePattern.Pattern, out object patternObj) &&
                patternObj is ValuePattern vp &&
                !vp.Current.IsReadOnly)
            {
                string navValue = targetDir.EndsWith('\\') ? targetDir : targetDir + "\\";
                vp.SetValue(navValue);
                nint hwnd = new(targetEdit.Current.NativeWindowHandle);
                if (hwnd != 0)
                {
                    _ = Win32Native.PostMessageW(hwnd, Win32Native.WmKeyDown, Win32Native.VkReturn, 0);
                    _ = Win32Native.PostMessageW(hwnd, Win32Native.WmKeyUp, Win32Native.VkReturn, 0);
                }

                WaitForNavigationCompletion(0, fileNameEdit, navValue);
                RestoreOriginalFilename(fileNameEdit, originalName);
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool SetEditAndSubmit(nint editHwnd, string text)
    {
        nint res = Win32Native.SendMessageTimeoutW(
            editHwnd,
            Win32Native.WmSetText,
            0,
            text,
            Win32Native.SmtoAbortIfHung,
            120,
            out _);
        if (res == 0) return false;

        _ = Win32Native.PostMessageW(editHwnd, Win32Native.WmKeyDown, Win32Native.VkReturn, 0);
        _ = Win32Native.PostMessageW(editHwnd, Win32Native.WmKeyUp, Win32Native.VkReturn, 0);
        return true;
    }

    private static void WaitForNavigationCompletion(nint addressEdit, nint fileNameEdit, string submittedValue)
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

            if (addressEdit != 0)
            {
                string addrText = Win32Native.GetWindowTextTimeout(addressEdit, 40);
                if (!string.IsNullOrWhiteSpace(addrText) &&
                    addrText.Contains(submittedValue.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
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

    private static nint FindFileNameEditControl(nint dialogHwnd)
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

    private static nint FindAddressBarEdit(nint dialogHwnd)
    {
        nint worker = Win32Native.FindWindowExW(dialogHwnd, 0, "WorkerW", null);
        if (worker == 0) return 0;

        nint rebar = Win32Native.FindWindowExW(worker, 0, "ReBarWindow32", null);
        if (rebar == 0) return 0;

        nint addressBand = Win32Native.FindWindowExW(rebar, 0, "Address Band Root", null);
        if (addressBand == 0) return 0;

        nint progress = Win32Native.FindWindowExW(addressBand, 0, "msctls_progress32", null);
        nint searchRoot = progress != 0 ? progress : addressBand;
        nint combo = Win32Native.FindWindowExW(searchRoot, 0, "ComboBoxEx32", null);
        if (combo == 0) return 0;

        nint innerCombo = Win32Native.FindWindowExW(combo, 0, "ComboBox", null);
        return innerCombo != 0 ? Win32Native.FindWindowExW(innerCombo, 0, "Edit", null) : 0;
    }
}
