using System.Net.Sockets;
using System.Text.Json;

namespace OpenWarfareRTS.Godot.Automation;

/// <summary>Serves a fixed registry on the private local socket supplied by the stdio launcher.</summary>
public sealed class WarfareMcpHost : IDisposable
{
    private sealed record Request(JsonElement Body, TaskCompletionSource<string> Reply);

    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly CancellationTokenSource _stop = new();
    private readonly WarfareMcpRegistry _registry;
    private Request? _pending;
    private int _disposed;

    public static string? SocketPath(IEnumerable<string> arguments)
    {
        const string prefix = "--warfare-mcp=";
        return arguments.SingleOrDefault(arg => arg.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
    }

    public WarfareMcpHost(string socketPath, WarfareMcpRegistry registry)
    {
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(socketPath))
                throw new ArgumentException("Warfare-MCP requires an absolute local socket path.");
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            _listener.Listen(1);
            _registry.Freeze();
        }
        catch
        {
            _listener.Dispose();
            _stop.Dispose();
            throw;
        }
        _ = ListenAsync(_stop.Token);
    }

    private async Task ListenAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                using var socket = await _listener.AcceptAsync(cancellation).ConfigureAwait(false);
                using var stream = new NetworkStream(socket);
                using var reader = new StreamReader(stream);
                using var writer = new StreamWriter(stream) { AutoFlush = true };
                while (await reader.ReadLineAsync(cancellation).ConfigureAwait(false) is { } line)
                {
                    if (line.Length > 8192) break;
                    using var document = JsonDocument.Parse(line);
                    var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Interlocked.Exchange(ref _pending, new Request(document.RootElement.Clone(), reply));
                    var result = await reply.Task.WaitAsync(cancellation).ConfigureAwait(false);
                    await writer.WriteLineAsync(result.AsMemory(), cancellation).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is IOException or SocketException or JsonException)
            {
                // A disconnected or invalid client can reconnect without stopping the match.
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    /// <summary>Call once per game frame on the game thread, when the local session is ready.</summary>
    public void Process()
    {
        if (Interlocked.Exchange(ref _pending, null) is { } request)
            _ = ReplyAsync(request);
    }

    private async Task ReplyAsync(Request request)
    {
        try
        {
            request.Reply.TrySetResult(JsonSerializer.Serialize(new { result = await _registry.Dispatch(request.Body) }));
        }
        catch (Exception error)
        {
            request.Reply.TrySetResult(JsonSerializer.Serialize(new { error = error.Message }));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _listener.Dispose();
        _stop.Dispose();
    }
}
