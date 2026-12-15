namespace SnapFind.Service;

/// <summary>
/// Command-line options for SnapFind.Service.
/// <list type="bullet">
/// <item><c>--service</c>: run under the Service Control Manager (falls back to a foreground process when not launched by SCM).</item>
/// <item><c>--standalone --parent-pid &lt;pid&gt;</c>: per-user elevated process that exits with its UI parent.</item>
/// <item><c>--pipe &lt;name&gt;</c>, <c>--mock</c>, <c>--no-profile-filter</c>: pipe override, mock engine, disable other-user profile filtering.</item>
/// </list>
/// </summary>
public sealed record ServiceOptions(
    bool Standalone,
    int? ParentPid,
    string PipeName,
    bool UseMock = false,
    bool RunAsWindowsService = false,
    bool FilterOtherUserProfiles = true)
{
    public const string DefaultPipeName = "SnapFind.Ipc.v1";

    /// <summary>SCM service name registered by the installer (<c>sc create SnapFindService ...</c>).</summary>
    public const string WindowsServiceName = "SnapFindService";

    public static ServiceOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        bool standalone = false;
        bool runAsService = false;
        int? parentPid = null;
        string pipeName = DefaultPipeName;
        bool useMock = false;
        bool filterProfiles = true;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--standalone", StringComparison.OrdinalIgnoreCase))
            {
                standalone = true;
                runAsService = false;
            }
            else if (string.Equals(arg, "--service", StringComparison.OrdinalIgnoreCase))
            {
                standalone = false;
                runAsService = true;
            }
            else if (string.Equals(arg, "--mock", StringComparison.OrdinalIgnoreCase))
            {
                useMock = true;
            }
            else if (string.Equals(arg, "--no-profile-filter", StringComparison.OrdinalIgnoreCase))
            {
                filterProfiles = false;
            }
            else if (string.Equals(arg, "--parent-pid", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (int.TryParse(args[++i], out int pid) && pid > 0)
                {
                    parentPid = pid;
                }
            }
            else if (string.Equals(arg, "--pipe", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                string candidate = args[++i].Trim();
                if (!string.IsNullOrEmpty(candidate))
                {
                    pipeName = candidate;
                }
            }
        }

        return new ServiceOptions(standalone, parentPid, pipeName, useMock, runAsService, filterProfiles);
    }
}
