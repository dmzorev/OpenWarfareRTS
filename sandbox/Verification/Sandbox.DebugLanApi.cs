using System;
using System.Linq;
using Godot;
#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DebugLanSmokeServer = OpenWarfareRTS.Network.DebugLanSmokeServer;
#endif

public partial class Sandbox
{
    private const string DebugLanApiFlag = "--debug-lan-api";
#if DEBUG
    private const string DebugLanTokenEnvironment = "OPENRTS_LAN_API_TOKEN";
    private DebugLanSmokeServer? _debugLanApi;
#endif

    private bool TryStartDebugLanApi(string[] args)
    {
        string prefix = DebugLanApiFlag + "=";
        if (!args.Any(arg => arg == DebugLanApiFlag || arg.StartsWith(prefix, StringComparison.Ordinal))) return false;
        try
        {
#if DEBUG
            if (args.Length != 1 || !args[0].StartsWith(prefix, StringComparison.Ordinal) ||
                !IPEndPoint.TryParse(args[0][prefix.Length..], out var endpoint) || !args[0][prefix.Length..].Contains(':'))
                throw new ArgumentException("Start the dedicated guest with --debug-lan-api=<IPv4>:<port>.");
            string executable = OS.GetExecutablePath();
            string project = ProjectSettings.GlobalizePath("res://");
            _debugLanApi = new(endpoint, System.Environment.GetEnvironmentVariable(DebugLanTokenEnvironment),
                (job, stop) => RunDebugLanGuestAsync(executable, project, job, stop));
            GD.Print($"OPENRTS_LAN_API_READY:{_debugLanApi.Endpoint} SHA256={_debugLanApi.CertificateSha256}");
            SetProcess(false);
            SetProcessInput(false);
            SetProcessUnhandledInput(false);
            Engine.MaxFps = 15;
#else
            throw new InvalidOperationException("The LAN smoke API requires a Debug build.");
#endif
        }
        catch (Exception error)
        {
            GD.PushError(error.Message);
            GetTree().Quit(1);
        }
        return true;
    }

    private void StopDebugLanApi()
    {
#if DEBUG
        _debugLanApi?.Dispose();
        _debugLanApi = null;
#endif
    }

#if DEBUG
    private static async Task<DebugLanSmokeServer.Result> RunDebugLanGuestAsync(string executable, string project,
        DebugLanSmokeServer.Job job, CancellationToken stop)
    {
        string hostname = Dns.GetHostName();
        string os = RuntimeInformation.OSDescription;
        DirectoryInfo? output = null;
        try
        {
            output = Directory.CreateTempSubdirectory("warfare-lan-api-");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            foreach (string arg in new[]
            {
                "--headless", "--path", project, "--log-file", Path.Combine(output.FullName, "engine.log"),
                "--", "--verify-network=join", $"--debug-network-smoke={output.FullName}", $"--debug-lan-run={job.RunId}",
                $"--network-port={job.Port}", "--lan-test=auto",
            })
                start.ArgumentList.Add(arg);
            start.Environment.Remove(DebugLanTokenEnvironment);
            start.Environment["OPENRTS_NETWORK_SMOKE_PASSWORD"] = job.Password;
            using var child = Process.Start(start) ?? throw new IOException("Godot did not start.");
            child.StandardInput.Close();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(TimeSpan.FromSeconds(55));
            var stdout = ReadLogTailAsync(child.StandardOutput);
            var stderr = ReadLogTailAsync(child.StandardError);
            string? error = null;
            try { await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
                await child.WaitForExitAsync().ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                error = "Godot exceeded 55 seconds.";
            }
            string log = ((await stdout.ConfigureAwait(false)) + "\n" + (await stderr.ConfigureAwait(false)))
                .Replace(job.Password, "[redacted]", StringComparison.Ordinal);
            var journal = new FileInfo(Path.Combine(output.FullName, "join.journal"));
            byte[]? data = null;
            if (journal.Exists)
            {
                if (journal.Length <= 4 * 1024 * 1024)
                    data = await File.ReadAllBytesAsync(journal.FullName, stop).ConfigureAwait(false);
                else error = "Match journal exceeds the artifact size limit.";
            }
            return new(hostname, os, child.ExitCode, log, data, error);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(hostname, os, null, "", null, error.Message);
        }
        finally
        {
            try { output?.Delete(recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<string> ReadLogTailAsync(StreamReader stream)
    {
        const int limit = 128 * 1024;
        var log = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            log.Append(buffer, 0, read);
            if (log.Length > limit) log.Remove(0, log.Length - limit);
        }
        return log.ToString();
    }
#endif
}
