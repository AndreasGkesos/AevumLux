using System.Diagnostics;
using AevumLux.Core.Services.Interfaces;

namespace AevumLux.Core.Services.Implementations;

/// <summary>
/// Manages AevumLux.TestIdentityServer as a child process. The published executable always
/// lives at "TestIdp\AevumLux.TestIdentityServer.exe" relative to this app's own executable
/// (<see cref="AppContext.BaseDirectory"/>) — the same relative layout in development (where
/// this service publishes it there on first run) and in an installed build (where the WiX
/// installer bundles it there ahead of time). The app never writes to this folder except during
/// that one-time development publish; an installed build only ever reads and executes it.
/// </summary>
public sealed class TestIdpProcessService : ITestIdpProcessService
{
    private const string LocalUrlValue = "http://localhost:7087";
    private const string SourceProjectRelativePath = @"..\..\..\..\..\AevumLux.TestIdentityServer\AevumLux.TestIdentityServer.csproj";

    private static readonly HttpClient ProbeClient = new() { Timeout = TimeSpan.FromSeconds(2) };

    private readonly object _lock = new();
    private Process? _process;
    private TestIdpStatus _status;
    private readonly Queue<string> _recentOutput = new();

    public TestIdpProcessService()
    {
        var testIdpDir = Path.Combine(AppContext.BaseDirectory, "TestIdp");
        ExecutablePath = Path.Combine(testIdpDir, "AevumLux.TestIdentityServer.exe");
        _status = File.Exists(ExecutablePath) ? TestIdpStatus.Stopped : TestIdpStatus.NotFound;
    }

    public TestIdpStatus Status
    {
        get { lock (_lock) return _status; }
        private set
        {
            lock (_lock)
            {
                if (_status == value)
                    return;
                _status = value;
            }
            StatusChanged?.Invoke(this, value);
        }
    }

    public string? FailureReason { get; private set; }

    public string LocalUrl => LocalUrlValue;

    public string ExecutablePath { get; }

    public event EventHandler<TestIdpStatus>? StatusChanged;

    public event EventHandler<string>? LogLineReceived;

    public async Task EnsurePublishedAsync()
    {
        if (File.Exists(ExecutablePath))
        {
            Status = TestIdpStatus.Stopped;
            return;
        }

        var sourceProject = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, SourceProjectRelativePath));
        if (!File.Exists(sourceProject))
        {
            // Installed build with no bundled IdP and no source project to publish from.
            Status = TestIdpStatus.NotFound;
            return;
        }

        Status = TestIdpStatus.Publishing;

        var testIdpDir = Path.Combine(AppContext.BaseDirectory, "TestIdp");
        var publishArgs = $"publish \"{sourceProject}\" -c Release -r win-x64 --self-contained true -o \"{testIdpDir}\"";

        try
        {
            var startInfo = new ProcessStartInfo("dotnet", publishArgs)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            using var publishProcess = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            publishProcess.OutputDataReceived += (_, e) => { if (e.Data is not null) LogLineReceived?.Invoke(this, e.Data); };
            publishProcess.ErrorDataReceived += (_, e) => { if (e.Data is not null) LogLineReceived?.Invoke(this, e.Data); };

            publishProcess.Start();
            publishProcess.BeginOutputReadLine();
            publishProcess.BeginErrorReadLine();
            await publishProcess.WaitForExitAsync();

            Status = publishProcess.ExitCode == 0 && File.Exists(ExecutablePath)
                ? TestIdpStatus.Stopped
                : TestIdpStatus.PublishFailed;
        }
        catch
        {
            Status = TestIdpStatus.PublishFailed;
        }
    }

    public async Task RefreshAsync()
    {
        if (!IsIdle(Status)) return;

        var reachable = await IsReachableAsync();

        // Re-check: our own process may have been started while the probe was in flight.
        var status = Status;
        if (!IsIdle(status)) return;

        if (reachable)
            Status = TestIdpStatus.RunningExternally;
        else if (status == TestIdpStatus.RunningExternally)
            Status = File.Exists(ExecutablePath) ? TestIdpStatus.Stopped : TestIdpStatus.NotFound;
    }

    private static bool IsIdle(TestIdpStatus status) => status is TestIdpStatus.Stopped
        or TestIdpStatus.NotFound or TestIdpStatus.Failed or TestIdpStatus.PublishFailed
        or TestIdpStatus.RunningExternally;

    private static async Task<bool> IsReachableAsync()
    {
        try
        {
            using var response = await ProbeClient.GetAsync($"{LocalUrlValue}/.well-known/openid-configuration");
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public async Task StartAsync()
    {
        // Starting a second copy would only fail on the busy port.
        await RefreshAsync();

        lock (_lock)
        {
            if (_status is TestIdpStatus.Running or TestIdpStatus.Starting or TestIdpStatus.RunningExternally)
                return;

            if (!File.Exists(ExecutablePath))
            {
                Status = TestIdpStatus.NotFound;
                return;
            }
        }

        FailureReason = null;
        lock (_recentOutput) _recentOutput.Clear();

        // Something that isn't the test server may be sitting on the port; say so instead of failing later.
        if (!IsPortFree())
        {
            FailureReason = PortBusyText;
            Status = TestIdpStatus.Failed;
            return;
        }

        Status = TestIdpStatus.Starting;

        var startInfo = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(ExecutablePath)!,
        };
        startInfo.EnvironmentVariables["ASPNETCORE_URLS"] = LocalUrlValue;

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) { Remember(e.Data); LogLineReceived?.Invoke(this, e.Data); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { Remember(e.Data); LogLineReceived?.Invoke(this, e.Data); } };
        process.Exited += (_, _) =>
        {
            lock (_lock)
            {
                if (_status is TestIdpStatus.Stopping)
                    return;
            }
            FailureReason = ExplainExit(process);
            Status = TestIdpStatus.Failed;
        };

        lock (_lock)
        {
            _process = process;
        }

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // Running means it answers, not that the process exists: wait for the discovery document.
        for (var i = 0; i < 60 && Status == TestIdpStatus.Starting; i++)
        {
            if (await IsReachableAsync()) break;
            await Task.Delay(250);
        }

        if (Status == TestIdpStatus.Starting)
            Status = TestIdpStatus.Running;
    }

    private static string PortBusyText =>
        $"Port {new Uri(LocalUrlValue).Port} is used by another program, so the test server can't start. Close that program and press Start again.";

    private static bool IsPortFree()
    {
        try
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, new Uri(LocalUrlValue).Port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    private void Remember(string line)
    {
        lock (_recentOutput)
        {
            _recentOutput.Enqueue(line);
            while (_recentOutput.Count > 20) _recentOutput.Dequeue();
        }
    }

    private string ExplainExit(Process process)
    {
        string[] lines;
        lock (_recentOutput) lines = _recentOutput.ToArray();

        if (lines.Any(l => l.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
                        || l.Contains("only one usage of each socket", StringComparison.OrdinalIgnoreCase)
                        || l.Contains("Failed to bind", StringComparison.OrdinalIgnoreCase)))
            return PortBusyText;

        int? code = null;
        try { code = process.ExitCode; } catch (InvalidOperationException) { }
        var last = lines.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        return $"The test server stopped on its own{(code is { } c ? $" (exit code {c})" : "")}." + (last is null ? "" : $" Its last message: {last.Trim()}");
    }

    public void Stop()
    {
        Process? process;
        lock (_lock)
        {
            if (_status is not (TestIdpStatus.Running or TestIdpStatus.Starting))
                return;

            process = _process;
            _status = TestIdpStatus.Stopping;
        }

        try
        {
            process?.Kill(entireProcessTree: true);
            process?.WaitForExit(5000);
        }
        catch
        {
            // Process may have already exited on its own.
        }
        finally
        {
            process?.Dispose();
            lock (_lock)
            {
                _process = null;
            }
            Status = TestIdpStatus.Stopped;
        }
    }

    public void Dispose() => Stop();
}
