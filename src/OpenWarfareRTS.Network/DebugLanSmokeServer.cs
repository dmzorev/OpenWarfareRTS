#if DEBUG
using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenWarfareRTS.Network;

/// <summary>Dedicated debug API for a LAN smoke guest. Each TLS connection carries one request and one reply.</summary>
public sealed class DebugLanSmokeServer : IDisposable
{
    public sealed record Job(string RunId, int Port, string Password);
    public sealed record Result(string Hostname, string Os, int? Status, string Log, byte[]? Journal, string? Error);
    private sealed record Request(string Method, string Token, string RunId, int Port, string Password);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private readonly TcpListener _listener;
    private readonly X509Certificate2 _certificate;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serve;

    public string CertificateSha256 => _certificate.GetCertHashString(HashAlgorithmName.SHA256);
    public IPEndPoint Endpoint => (IPEndPoint)_listener.LocalEndpoint;

    public DebugLanSmokeServer(IPEndPoint endpoint, string? token, Func<Job, CancellationToken, Task<Result>> run)
    {
        if (endpoint.AddressFamily != AddressFamily.InterNetwork || endpoint.Address.Equals(IPAddress.Any) ||
            endpoint.Address.Equals(IPAddress.Broadcast) || endpoint.Address.GetAddressBytes()[0] >= 224)
            throw new ArgumentException("Debug LAN API requires a specific unicast IPv4 address.", nameof(endpoint));
        if (!IsToken(token))
            throw new ArgumentException("Set OPENRTS_LAN_API_TOKEN to a 32-byte token encoded as 64 hex digits.");
        _listener = new(endpoint);
        _certificate = MatchCertificate.Create();
        try { _listener.Start(backlog: 1); }
        catch { _certificate.Dispose(); _stop.Dispose(); throw; }
        _serve = ServeAsync(Encoding.ASCII.GetBytes(token!), run, _stop.Token);
    }

    private async Task ServeAsync(byte[] token, Func<Job, CancellationToken, Task<Result>> run, CancellationToken stop)
    {
        var tls = new SslServerAuthenticationOptions { ServerCertificate = _certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 };
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var socket = await _listener.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                using var stream = new SslStream(socket.GetStream());
                try
                {
                    using var handshake = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    handshake.CancelAfter(TimeSpan.FromSeconds(4));
                    await stream.AuthenticateAsServerAsync(tls, handshake.Token).ConfigureAwait(false);
                    var size = new byte[4];
                    await stream.ReadExactlyAsync(size, handshake.Token).ConfigureAwait(false);
                    int length = BinaryPrimitives.ReadInt32BigEndian(size);
                    if (length is < 1 or > 2048) continue;
                    var body = new byte[length];
                    await stream.ReadExactlyAsync(body, handshake.Token).ConfigureAwait(false);
                    var request = JsonSerializer.Deserialize<Request>(body, Json);
                    if (request is null || !IsToken(request.Token) ||
                        !CryptographicOperations.FixedTimeEquals(token, Encoding.ASCII.GetBytes(request.Token)))
                    {
                        await ReplyAsync(stream, new { error = "Unauthorized." }, handshake.Token).ConfigureAwait(false);
                        continue;
                    }
                    if (request.Method != "lan_smoke.join.v1" || !Guid.TryParseExact(request.RunId, "N", out var runId) ||
                        request.Port is < 1 or > 65535 || request.Password is not { Length: 32 } ||
                        !request.Password.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
                    {
                        await ReplyAsync(stream, new { error = "Invalid LAN smoke request." }, handshake.Token).ConfigureAwait(false);
                        continue;
                    }
                    var result = await run(new(runId.ToString("N"), request.Port, request.Password), stop).ConfigureAwait(false);
                    using var send = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    send.CancelAfter(TimeSpan.FromSeconds(4));
                    await ReplyAsync(stream, result, send.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or SocketException or AuthenticationException or JsonException or OperationCanceledException)
                {
                    // A broken or expired connection leaves the listener available for the next request.
                }
            }
        }
        catch (Exception error) when (stop.IsCancellationRequested &&
            error is OperationCanceledException or SocketException or ObjectDisposedException) { }
        finally { CryptographicOperations.ZeroMemory(token); }
    }

    private static bool IsToken(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static async Task ReplyAsync<T>(Stream stream, T value, CancellationToken cancellation)
    {
        byte[] response = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, response.Length);
        await stream.WriteAsync(size, cancellation).ConfigureAwait(false);
        await stream.WriteAsync(response, cancellation).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        try { _serve.GetAwaiter().GetResult(); }
        finally { _certificate.Dispose(); _stop.Dispose(); }
    }
}
#endif
