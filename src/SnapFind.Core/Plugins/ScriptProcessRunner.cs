using System.Diagnostics;
using System.Text;

namespace SnapFind.Core.Plugins;

public sealed record ScriptRunResult(string StandardOutput, string StandardErrorTail, int ExitCode);

/// <summary>
/// Runs one oneshot script request: UTF-8 everywhere, stdin = single JSON line, stdout captured (capped),
/// stderr drained asynchronously from the start (a chatty script can never fill the 4 KB pipe and deadlock),
/// and the whole process tree is killed on timeout or cancellation.
/// </summary>
public static class ScriptProcessRunner
{
    public const int MaxStdoutChars = 1 << 20;
    private const int StderrTailChars = 2048;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static ProcessStartInfo CreateStartInfo(
        string command,
        IReadOnlyList<string> args,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        string resolved = ResolveCommand(command, workingDirectory);
        IReadOnlyList<string> effectiveArgs = IsPowerShell(resolved) ? WrapPowerShellUtf8(args, workingDirectory) : args;

        var psi = new ProcessStartInfo(resolved)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom
        };

        foreach (string a in effectiveArgs)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        if (extraEnvironment is not null)
        {
            foreach ((string key, string value) in extraEnvironment)
            {
                psi.Environment[key] = value;
            }
        }

        return psi;
    }

    public static async Task<ScriptRunResult> RunAsync(
        ProcessStartInfo startInfo,
        string stdinLine,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        using var process = new Process { StartInfo = startInfo };
        var stderrTail = new StringBuilder();

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stderrTail)
            {
                stderrTail.AppendLine(e.Data);
                if (stderrTail.Length > StderrTailChars * 2)
                {
                    stderrTail.Remove(0, stderrTail.Length - StderrTailChars);
                }
            }
        };

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"无法启动 \"{startInfo.FileName}\"：{ex.Message}", ex);
        }

        process.BeginErrorReadLine();

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        // Killing the tree closes the stdout pipe, which unblocks the synchronous pipe read underneath.
        using CancellationTokenRegistration killOnCancel = linked.Token.Register(static state => KillTree((Process)state!), process);

        try
        {
            Task<string> stdoutTask = ReadCappedAsync(process.StandardOutput, MaxStdoutChars);

            try
            {
                await process.StandardInput.WriteLineAsync(stdinLine.AsMemory(), linked.Token).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(linked.Token).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Script exited (or never reads stdin): keep reading whatever it printed.
            }

            string stdout = await stdoutTask.WaitAsync(linked.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);

            string tail;
            lock (stderrTail)
            {
                tail = stderrTail.ToString();
            }

            return new ScriptRunResult(stdout, tail, process.ExitCode);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"脚本超过 {timeout.TotalMilliseconds:0} ms 未返回，已强制终止");
        }
        finally
        {
            KillTree(process);
        }
    }

    private static async Task<string> ReadCappedAsync(StreamReader reader, int maxChars)
    {
        var sb = new StringBuilder();
        char[] buffer = new char[4096];
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read == 0)
            {
                return sb.ToString();
            }

            if (sb.Length + read > maxChars)
            {
                throw new InvalidDataException($"脚本 stdout 超过 {maxChars / 1024} KB 上限");
            }

            sb.Append(buffer, 0, read);
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited or never started.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Access denied while the process is terminating.
        }
    }

    private static string ResolveCommand(string command, string workingDirectory)
    {
        if (command.IndexOfAny(['\\', '/']) >= 0 || Path.IsPathRooted(command))
        {
            return Path.GetFullPath(Path.Combine(workingDirectory, command));
        }

        string local = Path.Combine(workingDirectory, command);
        return File.Exists(local) ? local : command;
    }

    internal static bool IsPowerShell(string command)
    {
        string name = Path.GetFileNameWithoutExtension(command);
        return name.Equals("powershell", StringComparison.OrdinalIgnoreCase)
            || name.Equals("pwsh", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Rewrites <c>-File script.ps1 a b</c> into <c>-Command</c> with a UTF-8 console prefix so Windows PowerShell 5.1
    /// on a Chinese (GBK) system neither garbles the JSON request nor its output.
    /// </summary>
    internal static IReadOnlyList<string> WrapPowerShellUtf8(IReadOnlyList<string> args, string workingDirectory)
    {
        int fileIdx = -1;
        for (int i = 0; i < args.Count - 1; i++)
        {
            if (args[i].Equals("-File", StringComparison.OrdinalIgnoreCase) || args[i].Equals("-f", StringComparison.OrdinalIgnoreCase))
            {
                fileIdx = i;
                break;
            }
        }

        if (fileIdx < 0)
        {
            return args;
        }

        var result = new List<string>();
        for (int i = 0; i < fileIdx; i++)
        {
            result.Add(args[i]);
        }

        if (!result.Any(a => a.Equals("-NoProfile", StringComparison.OrdinalIgnoreCase)))
        {
            result.Insert(0, "-NoProfile");
        }

        if (!result.Any(a => a.Equals("-NonInteractive", StringComparison.OrdinalIgnoreCase)))
        {
            result.Insert(1, "-NonInteractive");
        }

        var script = new StringBuilder(
            "$OutputEncoding = [Console]::InputEncoding = [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false; & ");
        // "& file.ps1" never searches the current directory, so pin the script to an absolute path.
        script.Append(QuotePs(Path.GetFullPath(Path.Combine(workingDirectory, args[fileIdx + 1]))));
        for (int i = fileIdx + 2; i < args.Count; i++)
        {
            script.Append(' ').Append(QuotePs(args[i]));
        }

        script.Append("; exit $LASTEXITCODE");
        result.Add("-Command");
        result.Add(script.ToString());
        return result;
    }

    private static string QuotePs(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
