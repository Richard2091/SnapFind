using System.Diagnostics;
using SnapFind.PluginSdk;

namespace SnapFind.Core.Plugins;

/// <summary>
/// Lets a plugin declare a query budget different from the orchestrator's default 500 ms
/// (oneshot scripts need debounce + interpreter start-up + their own 1500 ms hard kill).
/// </summary>
public interface IPluginQueryTimeoutPolicy
{
    TimeSpan QueryTimeout { get; }
}

/// <summary>
/// Lets a plugin mark some of its results as informational (hints, status lines): confirming them is a no-op
/// and the launcher stays open instead of reporting an execution failure.
/// </summary>
public interface IPluginActionProbe
{
    bool CanExecute(SearchResultItem item);
}

/// <summary>
/// Host-side side effects that script plugin results may request after the user confirms an item.
/// </summary>
public interface IPluginHostServices
{
    void CopyText(string text);

    void OpenUrl(Uri url);
}

/// <summary>
/// Default host services: opens URLs with the shell, delegates clipboard access to the UI layer.
/// </summary>
public sealed class DefaultPluginHostServices(Action<string> copyText) : IPluginHostServices
{
    public void CopyText(string text) => copyText(text);

    public void OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        using Process? _ = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
    }
}
