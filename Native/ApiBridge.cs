using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;

namespace Andremu;

// Only opened by an explicit companion launch. Framing is identical in both directions.
internal sealed class ApiServer : IDisposable
{
    internal sealed record PipeRequest(string Method, JsonElement[]? Args);
    internal sealed record PipeResponse(object? result = null, string? error = null);
    static readonly JsonSerializerOptions Wire = new() { PropertyNameCaseInsensitive = true, MaxDepth = 12 };
    readonly CancellationTokenSource lifetime = new();
    public void Start(Shell owner, string token)
    {
        if (token.Length != 32 || !token.All(char.IsAsciiHexDigit)) throw new ArgumentException("Invalid companion ID.");
        _ = ListenAsync(owner, "Andremu.Api." + token, lifetime.Token);
    }
    internal static async Task<PipeRequest> ReadAsync(Stream input, CancellationToken cancel)
    {
        var prefix = new byte[4];
        await input.ReadExactlyAsync(prefix, cancel);
        var length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length is < 2 or > 65536) throw new InvalidDataException("Invalid request length.");
        var payload = new byte[length];
        await input.ReadExactlyAsync(payload, cancel);
        var req = JsonSerializer.Deserialize<PipeRequest>(payload, Wire);
        return req is { Method.Length: > 0 and <= 64, Args.Length: <= 8 } ? req : throw new InvalidDataException("Invalid companion request.");
    }
    static async Task WriteAsync(Stream output, PipeResponse response, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(response);
        if (bytes.Length > 4 * 1024 * 1024) throw new InvalidDataException("Response too large.");
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, bytes.Length);
        await output.WriteAsync(prefix, token);
        await output.WriteAsync(bytes, token);
    }

    // Started on the WinForms context so request dispatch always owns the UI thread.
    static async Task ListenAsync(Shell owner, string name, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(5000);
                var req = await ReadAsync(server, deadline.Token);
                deadline.CancelAfter(Timeout.Infinite);
                var response = await owner.HandleRequest(req);
                deadline.CancelAfter(5000);
                await WriteAsync(server, response, deadline.Token);
            }
            catch (OperationCanceledException) { if (token.IsCancellationRequested) return; }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                if (!token.IsCancellationRequested) await Task.Delay(150);
            }
        }
    }

    public void Dispose()
    {
        if (lifetime.IsCancellationRequested) return;
        lifetime.Cancel();
        lifetime.Dispose();
    }
}

