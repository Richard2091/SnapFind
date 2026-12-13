namespace SnapFind.Service;

public sealed record ServiceOptions(
    bool Standalone,
    int? ParentPid,
    string PipeName,
    bool UseMock = false)
{
    public const string DefaultPipeName = "SnapFind.Ipc.v1";

    public static ServiceOptions Parse(string[] args)
    {
        bool standalone = false;
        int? parentPid = null;
        string pipeName = DefaultPipeName;
        bool useMock = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--standalone", StringComparison.OrdinalIgnoreCase))
            {
                standalone = true;
            }
            else if (string.Equals(arg, "--service", StringComparison.OrdinalIgnoreCase))
            {
                standalone = false;
            }
            else if (string.Equals(arg, "--mock", StringComparison.OrdinalIgnoreCase))
            {
                useMock = true;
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

        return new ServiceOptions(standalone, parentPid, pipeName, useMock);
    }
}
