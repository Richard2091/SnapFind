using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using SnapFind.Core.Ipc;
using SnapFind.Engine;
using SnapFind.Protocol;
using SnapFind.Service;
using Xunit;

namespace SnapFind.Core.Tests;

/// <summary>
/// Windows Service hosting & pipe hardening (docs/architecture.md §2.1). Everything runs in-process:
/// no Windows service is installed, registered, started or stopped.
/// </summary>
public sealed partial class ServiceHostingSecurityTests
{
    // ---------------------------------------------------------------- options

    [Fact]
    public void ServiceOptions_Parse_ServiceFlag_SelectsScmHostingWithProfileFilterOn()
    {
        ServiceOptions service = ServiceOptions.Parse(["--service"]);
        Assert.True(service.RunAsWindowsService);
        Assert.False(service.Standalone);
        Assert.True(service.FilterOtherUserProfiles);
        Assert.Equal(ServiceOptions.DefaultPipeName, service.PipeName);

        ServiceOptions standalone = ServiceOptions.Parse(["--standalone", "--parent-pid", "42"]);
        Assert.False(standalone.RunAsWindowsService);
        Assert.True(standalone.Standalone);
        Assert.Equal(42, standalone.ParentPid);

        ServiceOptions unfiltered = ServiceOptions.Parse(["--service", "--no-profile-filter"]);
        Assert.False(unfiltered.FilterOtherUserProfiles);
    }

    // ---------------------------------------------------------------- pipe DACL

    [Fact]
    public void PipeSecurity_ServiceMode_GrantsAuthenticatedUsersBasicConnectOnly()
    {
        var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);

        List<PipeAccessRule> rules = GetRules(PipeSecurityFactory.Create(standalone: false));

        PipeAccessRule auth = Assert.Single(rules, r => r.IdentityReference.Equals(authenticatedUsers));
        Assert.Equal(AccessControlType.Allow, auth.AccessControlType);
        // PipeAccessRule always adds SYNCHRONIZE to Allow ACEs; nothing beyond plain read/write is granted.
        Assert.Equal(PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, auth.PipeAccessRights);
        Assert.Equal((PipeAccessRights)0, auth.PipeAccessRights & PipeAccessRights.CreateNewInstance);
        Assert.Equal((PipeAccessRights)0, auth.PipeAccessRights & PipeAccessRights.ChangePermissions);

        Assert.Contains(rules, r => r.IdentityReference.Equals(network) && r.AccessControlType == AccessControlType.Deny);
    }

    [Fact]
    public void PipeSecurity_StandaloneMode_NeverOpensToAuthenticatedUsers()
    {
        var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        using WindowsIdentity me = WindowsIdentity.GetCurrent();

        List<PipeAccessRule> rules = GetRules(PipeSecurityFactory.Create(standalone: true));

        Assert.DoesNotContain(rules, r => r.IdentityReference.Equals(authenticatedUsers));
        Assert.Contains(rules, r =>
            r.IdentityReference.Equals(me.User) &&
            r.AccessControlType == AccessControlType.Allow &&
            r.PipeAccessRights == PipeAccessRights.FullControl);
    }

    // ---------------------------------------------------------------- client admission

    [Theory]
    [InlineData(IntegrityLevelRids.Untrusted, false, ClientRejectReason.LowIntegrity)]
    [InlineData(IntegrityLevelRids.Low, false, ClientRejectReason.LowIntegrity)]
    [InlineData(IntegrityLevelRids.Medium - 1, false, ClientRejectReason.LowIntegrity)]
    [InlineData(IntegrityLevelRids.Medium, false, ClientRejectReason.None)]
    [InlineData(IntegrityLevelRids.MediumPlus, false, ClientRejectReason.None)]
    [InlineData(IntegrityLevelRids.High, false, ClientRejectReason.None)]
    [InlineData(IntegrityLevelRids.System, false, ClientRejectReason.None)]
    [InlineData(IntegrityLevelRids.Low, true, ClientRejectReason.AppContainer)]
    [InlineData(IntegrityLevelRids.Medium, true, ClientRejectReason.AppContainer)]
    public void ClientAdmissionPolicy_RejectsLowIntegrityAndAppContainer(int integrityRid, bool isAppContainer, ClientRejectReason expected)
    {
        var client = new PipeClientInfo(1234, null, integrityRid, isAppContainer, 1);
        Assert.Equal(expected, ClientAdmissionPolicy.Evaluate(client));
    }

    [Fact]
    public void PipeClientInspector_CurrentProcess_IsMediumOrHigherAndNotAppContainer()
    {
        using WindowsIdentity me = WindowsIdentity.GetCurrent();
        using Process self = Process.GetCurrentProcess();

        PipeClientInfo? info = PipeClientInspector.TryInspectProcess(Environment.ProcessId);

        Assert.NotNull(info);
        Assert.True(info!.IntegrityRid >= IntegrityLevelRids.Medium, $"IL rid 0x{info.IntegrityRid:X}");
        Assert.False(info.IsAppContainer);
        Assert.Equal(me.User, info.UserSid);
        Assert.Equal(self.SessionId, info.SessionId);
        Assert.Equal(ClientRejectReason.None, ClientAdmissionPolicy.Evaluate(info));
    }

    [Fact]
    public void PipeClientInspector_RealLowIntegrityToken_IsReadAsLowAndRejected()
    {
        using SafeAccessTokenHandle lowToken = LowIntegrityToken.CreateFromCurrentProcess();

        PipeClientInfo? info = PipeClientInspector.TryInspectToken(lowToken, processId: 4242);

        Assert.NotNull(info);
        Assert.Equal(IntegrityLevelRids.Low, info!.IntegrityRid);
        Assert.False(info.IsAppContainer);
        Assert.Equal(ClientRejectReason.LowIntegrity, ClientAdmissionPolicy.Evaluate(info));
    }

    [Fact]
    public async Task PipeClientInspector_Verify_ResolvesConnectedClientProcessId()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

        Task accept = server.WaitForConnectionAsync();
        await client.ConnectAsync(3_000);
        await accept.WaitAsync(TimeSpan.FromSeconds(3));

        ClientAdmission admission = PipeClientInspector.Verify(server);

        Assert.True(admission.IsAllowed, admission.Reason.ToString());
        Assert.NotNull(admission.Client);
        Assert.Equal(Environment.ProcessId, admission.Client!.ProcessId);
    }

    [Fact]
    public async Task ServiceModeHost_WithRealDaclAndClientCheck_ServesLocalMediumClient()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        await using var host = new PipeServerHost(pipeName, standalone: false, new MockIndexEngine());
        var firstInstance = host.CreateListeningInstance(firstInstance: true);

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using var client = new SnapFindIpcClient(pipeName);
        await client.ConnectAsync(TimeSpan.FromSeconds(3));
        StatusResponse status = await client.GetStatusAsync();

        Assert.Equal("Service", status.ServiceMode);
        Assert.Equal(0, host.RejectedClientCount);

        await hostCts.CancelAsync();
        await serverTask;
    }

    [Fact]
    public async Task RejectedClient_IsDroppedBeforeHandshake_AndFreesItsSlot()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        int connections = 0;
        var options = new PipeServerHostOptions
        {
            // First connection behaves like a Low IL caller, later ones are fine.
            ClientVerifier = _ => Interlocked.Increment(ref connections) == 1
                ? ClientAdmission.Reject(ClientRejectReason.LowIntegrity)
                : ClientAdmission.Allow(null),
            ProfileFilterFactory = _ => UserProfilePathFilter.None
        };

        await using var host = new PipeServerHost(pipeName, standalone: false, new MockIndexEngine(), options);
        var firstInstance = host.CreateListeningInstance(firstInstance: true);

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using (var rejected = new SnapFindIpcClient(pipeName))
        {
            await rejected.ConnectAsync(TimeSpan.FromSeconds(3));
            await WaitUntilAsync(() => rejected.ConnectionState == IpcConnectionState.Disconnected, TimeSpan.FromSeconds(3));
            await Assert.ThrowsAnyAsync<IOException>(() => rejected.GetStatusAsync());
        }

        Assert.Equal(1, host.RejectedClientCount);

        await using var accepted = new SnapFindIpcClient(pipeName);
        await accepted.ConnectAsync(TimeSpan.FromSeconds(3));
        StatusResponse status = await accepted.GetStatusAsync();
        Assert.Equal("Service", status.ServiceMode);

        await hostCts.CancelAsync();
        await serverTask;
    }

    // ---------------------------------------------------------------- connection cap

    [Fact]
    public async Task ConnectionLimit_FifthClientWaitsUntilASlotFrees()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        var options = new PipeServerHostOptions { ProfileFilterFactory = _ => UserProfilePathFilter.None };
        await using var host = new PipeServerHost(pipeName, standalone: false, new MockIndexEngine(), options);
        var firstInstance = host.CreateListeningInstance(firstInstance: true);

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        var clients = new List<SnapFindIpcClient>();
        try
        {
            for (int i = 0; i < PipeServerHost.MaxConcurrentClients; i++)
            {
                var c = new SnapFindIpcClient(pipeName);
                clients.Add(c);
                await c.ConnectAsync(TimeSpan.FromSeconds(3));
                _ = await c.GetStatusAsync();
            }

            Assert.Equal(PipeServerHost.MaxConcurrentClients, host.ActiveClientCount);

            await using var fifth = new SnapFindIpcClient(pipeName);
            await Assert.ThrowsAsync<TimeoutException>(() => fifth.ConnectAsync(TimeSpan.FromMilliseconds(400)));

            await clients[0].DisposeAsync();
            clients.RemoveAt(0);

            await fifth.ConnectAsync(TimeSpan.FromSeconds(3));
            StatusResponse status = await fifth.GetStatusAsync();
            Assert.NotNull(status);
            Assert.Equal(PipeServerHost.MaxConcurrentClients, host.ActiveClientCount);
        }
        finally
        {
            foreach (SnapFindIpcClient c in clients)
            {
                await c.DisposeAsync();
            }
        }

        await hostCts.CancelAsync();
        await serverTask;
    }

    // ---------------------------------------------------------------- reindex cooldown

    [Fact]
    public async Task ReindexCooldown_IsFiveSecondsAndGlobalAcrossClients()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        var clock = new ManualTimeProvider(); // starts at timestamp 0 on purpose
        var options = new PipeServerHostOptions { TimeProvider = clock, ProfileFilterFactory = _ => UserProfilePathFilter.None };
        await using var host = new PipeServerHost(pipeName, standalone: false, new MockIndexEngine(), options);
        var firstInstance = host.CreateListeningInstance(firstInstance: true);

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using var a = new SnapFindIpcClient(pipeName);
        await using var b = new SnapFindIpcClient(pipeName);
        await a.ConnectAsync(TimeSpan.FromSeconds(3));
        await b.ConnectAsync(TimeSpan.FromSeconds(3));

        Assert.True(PipeServerHost.ReindexCooldown >= TimeSpan.FromSeconds(5));
        Assert.True((await a.ReindexAsync()).Accepted);

        clock.Advance(TimeSpan.FromSeconds(4.9));
        IpcRemoteException fromOtherClient = await Assert.ThrowsAsync<IpcRemoteException>(() => b.ReindexAsync());
        Assert.Equal(IpcErrorCodes.RateLimited, fromOtherClient.Code);

        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True((await b.ReindexAsync(new ReindexRequest("C:"))).Accepted);

        IpcRemoteException immediate = await Assert.ThrowsAsync<IpcRemoteException>(() => a.ReindexAsync());
        Assert.Equal(IpcErrorCodes.RateLimited, immediate.Code);

        await hostCts.CancelAsync();
        await serverTask;
    }

    // ---------------------------------------------------------------- other users' profile paths

    [Fact]
    public void ProfileFilter_ForClient_BlocksOtherUsersButKeepsOwnAndSharedProfiles()
    {
        const string alice = "S-1-5-21-111-222-333-1001";
        const string bob = "S-1-5-21-111-222-333-1002";
        const string carol = "S-1-12-1-444-555-666-777";
        string[] children =
        [
            @"C:\Users\Alice", @"C:\Users\Bob", @"C:\Users\Public", @"C:\Users\Default",
            @"C:\Users\Default User", @"C:\Users\All Users", @"C:\Users\Orphaned"
        ];
        var profiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [alice] = @"C:\Users\Alice",
            [bob] = @"C:\Users\Bob",
            [carol] = @"D:\Profiles\Carol\",
            ["S-1-5-18"] = @"C:\Windows\system32\config\systemprofile"
        };

        UserProfilePathFilter filter = UserProfilePathFilter.ForClient(alice, children, profiles);

        Assert.Equal(
            ExpectedBlockedForAlice.Order(StringComparer.OrdinalIgnoreCase),
            filter.BlockedRoots.Order(StringComparer.OrdinalIgnoreCase));

        Assert.True(filter.IsAtOrUnderBlockedRoot(@"C:\Users\Bob"));
        Assert.True(filter.IsAtOrUnderBlockedRoot(@"c:\users\bob\Documents\secret.txt"));
        Assert.True(filter.IsAtOrUnderBlockedRoot(@"D:\Profiles\Carol\AppData"));
        Assert.False(filter.IsAtOrUnderBlockedRoot(@"C:\Users\Bobby\Documents"));
        Assert.False(filter.IsAtOrUnderBlockedRoot(@"C:\Users\Alice\Desktop"));
        Assert.False(filter.IsAtOrUnderBlockedRoot(@"C:\Users\Public\Documents"));
        Assert.False(filter.IsAtOrUnderBlockedRoot(@"C:\Users"));
        Assert.False(filter.IsAtOrUnderBlockedRoot(@"C:\Windows\system32\config\systemprofile\x"));

        // The profile folder entry itself stays visible; its contents do not.
        Assert.False(filter.Hides(new SearchResultDto("Bob", @"C:\Users", true, 100, [])));
        Assert.True(filter.Hides(new SearchResultDto("notes.txt", @"C:\Users\Bob\Desktop", false, 100, [])));

        UserProfilePathFilter unknownClient = UserProfilePathFilter.ForClient(null, children, profiles);
        Assert.True(unknownClient.IsAtOrUnderBlockedRoot(@"C:\Users\Alice\Desktop"));
        Assert.False(unknownClient.IsAtOrUnderBlockedRoot(@"C:\Users\Public\Desktop"));
    }

    [Fact]
    public void ProfileFilter_FromThisMachine_NeverHidesCurrentUsersOwnProfile()
    {
        using WindowsIdentity me = WindowsIdentity.GetCurrent();
        string ownProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        UserProfilePathFilter filter = UserProfilePathFilter.CreateForClient(me.User);

        Assert.False(filter.IsAtOrUnderBlockedRoot(Path.Combine(ownProfile, "Documents")));
        Assert.DoesNotContain(filter.BlockedRoots, root => root.Length <= 3);
    }

    [Fact]
    public async Task Search_HidesOtherUsersProfileResults_PerClientSession()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        var options = new PipeServerHostOptions
        {
            ClientVerifier = _ => ClientAdmission.Allow(null),
            ProfileFilterFactory = _ => new UserProfilePathFilter([@"C:\Users\Richard"])
        };
        await using var host = new PipeServerHost(pipeName, standalone: false, new MockIndexEngine(), options);
        var firstInstance = host.CreateListeningInstance(firstInstance: true);

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using var client = new SnapFindIpcClient(pipeName);
        await client.ConnectAsync(TimeSpan.FromSeconds(3));

        // Mock "dy" hits: 电影素材_2026 (E:\Assets\Movies) and 订阅清单.xlsx (C:\Users\Richard\Documents).
        SearchResponse filtered = await client.SearchAsync(new SearchRequest("dy"));
        Assert.Contains(filtered.Items, i => i.Name.StartsWith("电影素材", StringComparison.Ordinal));
        Assert.DoesNotContain(filtered.Items, i => i.ParentPath.StartsWith(@"C:\Users\Richard", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, filtered.TotalMatched);

        SearchResponse scoped = await client.SearchAsync(new SearchRequest("dy", ScopePath: @"C:\Users\Richard"));
        Assert.Empty(scoped.Items);
        Assert.Equal(0, scoped.TotalMatched);

        await hostCts.CancelAsync();
        await serverTask;
    }

    [Fact]
    public async Task Search_WithProfileFilterDisabled_ReturnsAllUsersResults()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        var options = new PipeServerHostOptions
        {
            FilterOtherUserProfiles = false,
            ClientVerifier = _ => ClientAdmission.Allow(null),
            ProfileFilterFactory = _ => new UserProfilePathFilter([@"C:\Users\Richard"])
        };
        await using var host = new PipeServerHost(pipeName, standalone: false, new MockIndexEngine(), options);
        var firstInstance = host.CreateListeningInstance(firstInstance: true);

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using var client = new SnapFindIpcClient(pipeName);
        await client.ConnectAsync(TimeSpan.FromSeconds(3));

        SearchResponse all = await client.SearchAsync(new SearchRequest("dy"));
        Assert.Contains(all.Items, i => i.Name.StartsWith("订阅清单", StringComparison.Ordinal));
        Assert.Equal(2, all.TotalMatched);

        await hostCts.CancelAsync();
        await serverTask;
    }

    // ---------------------------------------------------------------- SCM lifecycle (no SCM involved)

    [Fact]
    public void ServiceLifecycle_ReportsStartRunningStopStoppedSequence()
    {
        var reports = new List<ServiceStatusReport>();
        using var listening = new ManualResetEventSlim();
        using var lifecycle = new ServiceLifecycle(
            (onListening, stopToken) =>
            {
                onListening();
                listening.Set();
                stopToken.WaitHandle.WaitOne();
                return 0;
            },
            r => { lock (reports) { reports.Add(r); } });

        var serviceMain = new Thread(() => lifecycle.Run()) { IsBackground = true };
        serviceMain.Start();
        Assert.True(listening.Wait(TimeSpan.FromSeconds(3)));
        Assert.Equal(ServiceRunState.Running, lifecycle.Current.State);
        Assert.True(lifecycle.Current.AcceptsStop);

        const uint pause = 2, interrogate = 4, stop = 1;
        Assert.Equal(120u, lifecycle.HandleControl(pause)); // ERROR_CALL_NOT_IMPLEMENTED
        Assert.Equal(0u, lifecycle.HandleControl(interrogate));
        Assert.Equal(0u, lifecycle.HandleControl(stop));
        Assert.True(serviceMain.Join(TimeSpan.FromSeconds(3)));

        ServiceRunState[] states;
        lock (reports)
        {
            states = reports.Select(r => r.State).ToArray();
        }

        Assert.Equal(
            [ServiceRunState.StartPending, ServiceRunState.Running, ServiceRunState.Running, ServiceRunState.StopPending, ServiceRunState.Stopped],
            states);
        Assert.False(reports[0].AcceptsStop);
        Assert.True(reports[0].CheckPoint > 0 && reports[0].WaitHintMs > 0);
        Assert.True(reports[3].CheckPoint > 0 && reports[3].WaitHintMs > 0);
        Assert.Equal(0u, reports[4].Win32ExitCode);
        Assert.False(reports[4].AcceptsStop);
    }

    [Fact]
    public void ServiceLifecycle_FailingBody_ReportsServiceSpecificExitCode()
    {
        var reports = new List<ServiceStatusReport>();
        using var lifecycle = new ServiceLifecycle((_, _) => ServerRunner.ExitAlreadyRunning, reports.Add);

        int exit = lifecycle.Run();

        Assert.Equal(ServerRunner.ExitAlreadyRunning, exit);
        Assert.Equal([ServiceRunState.StartPending, ServiceRunState.Stopped], reports.Select(r => r.State));
        Assert.Equal(1066u, reports[^1].Win32ExitCode); // ERROR_SERVICE_SPECIFIC_ERROR
        Assert.Equal((uint)ServerRunner.ExitAlreadyRunning, reports[^1].ServiceSpecificExitCode);

        var crashReports = new List<ServiceStatusReport>();
        using var crashing = new ServiceLifecycle((_, _) => throw new InvalidOperationException("boom"), crashReports.Add);
        Assert.Equal(1, crashing.Run());
        Assert.Equal(ServiceRunState.Stopped, crashReports[^1].State);
        Assert.Equal(1066u, crashReports[^1].Win32ExitCode);
    }

    // ---------------------------------------------------------------- foreground runner (the --standalone path)

    [Fact]
    public async Task ServerRunner_Standalone_ServesUntilCancelled_AndRefusesSquattedPipeName()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        ServiceOptions options = ServiceOptions.Parse(["--standalone", "--pipe", pipeName, "--mock"]);
        using var listening = new ManualResetEventSlim();
        using var stopCts = new CancellationTokenSource();

        Task<int> runner = Task.Factory.StartNew(
            () => ServerRunner.Run(options, listening.Set, stopCts.Token),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        Assert.True(listening.Wait(TimeSpan.FromSeconds(5)));

        await using (var client = new SnapFindIpcClient(pipeName))
        {
            await client.ConnectAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("Standalone", (await client.GetStatusAsync()).ServiceMode);
        }

        await stopCts.CancelAsync();
        Assert.Equal(ServerRunner.ExitOk, await runner.WaitAsync(TimeSpan.FromSeconds(5)));

        // Someone else already owns the pipe name: the runner must not join its instances.
        string squatted = $"SnapFind.Test.{Guid.NewGuid():N}";
        using var squatter = new NamedPipeServerStream(squatted, PipeDirection.InOut, PipeServerHost.MaxConcurrentClients);
        ServiceOptions squattedOptions = ServiceOptions.Parse(["--standalone", "--pipe", squatted, "--mock"]);
        int exit = await Task.Factory.StartNew(
            () => ServerRunner.Run(squattedOptions, static () => { }, CancellationToken.None),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ServerRunner.ExitPipeUnavailable, exit);
    }

    // ---------------------------------------------------------------- helpers

    private static readonly string[] ExpectedBlockedForAlice = [@"C:\Users\Bob", @"C:\Users\Orphaned", @"D:\Profiles\Carol"];

    private static List<PipeAccessRule> GetRules(PipeSecurity security)
        => security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToList();

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition not met in time.");
            await Task.Delay(15);
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
    }

    /// <summary>Duplicates this process's token and lowers it to Low IL (no privilege required).</summary>
    private static unsafe partial class LowIntegrityToken
    {
        private const uint MaximumAllowed = 0x02000000;
        private const int SecurityImpersonation = 2;
        private const int TokenPrimary = 1;
        private const int TokenIntegrityLevel = 25;
        private const uint SeGroupIntegrity = 0x00000020;

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenMandatoryLabel
        {
            public nint Sid;
            public uint Attributes;
        }

        public static SafeAccessTokenHandle CreateFromCurrentProcess()
        {
            using WindowsIdentity current = WindowsIdentity.GetCurrent(TokenAccessLevels.Duplicate | TokenAccessLevels.Query);
            if (!DuplicateTokenEx(current.AccessToken.DangerousGetHandle(), MaximumAllowed, 0, SecurityImpersonation, TokenPrimary, out nint duplicate))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            var handle = new SafeAccessTokenHandle(duplicate);
            var lowSid = new SecurityIdentifier("S-1-16-4096");
            byte[] sid = new byte[lowSid.BinaryLength];
            lowSid.GetBinaryForm(sid, 0);

            fixed (byte* pSid = sid)
            {
                var label = new TokenMandatoryLabel { Sid = (nint)pSid, Attributes = SeGroupIntegrity };
                if (!SetTokenInformation(duplicate, TokenIntegrityLevel, &label, (uint)(sizeof(TokenMandatoryLabel) + sid.Length)))
                {
                    int error = Marshal.GetLastPInvokeError();
                    handle.Dispose();
                    throw new Win32Exception(error);
                }
            }

            return handle;
        }

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool DuplicateTokenEx(
            nint existingToken,
            uint desiredAccess,
            nint tokenAttributes,
            int impersonationLevel,
            int tokenType,
            out nint newToken);

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetTokenInformation(nint token, int tokenInformationClass, void* tokenInformation, uint tokenInformationLength);
    }
}
