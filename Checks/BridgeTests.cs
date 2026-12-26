using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;

namespace Andremu;

internal static class BridgeTests
{
    public static void Run(Shell shell)
    {
        var key = Guid.NewGuid().ToString("N");
        shell.OpenRequest(["--companion", key]);
        var job = Task.Run(async () =>
        {
            using var timeout = new CancellationTokenSource(10000);
            var token = timeout.Token;
            async Task<JsonElement> Send(string method, params object[] args)
            {
                using var client = new NamedPipeClientStream(".", "Andremu.Api." + key, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(token);
                var body = JsonSerializer.SerializeToUtf8Bytes(new { method, args });
                var size = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(size, body.Length);
                await client.WriteAsync(size.AsMemory(0, 2), token);
                await client.WriteAsync(size.AsMemory(2), token);
                await client.WriteAsync(body, token);
                await client.ReadExactlyAsync(size, token);
                var reply = new byte[BinaryPrimitives.ReadInt32LittleEndian(size)];
                await client.ReadExactlyAsync(reply, token);
                return JsonSerializer.Deserialize<JsonElement>(reply);
            }
            if ((await Send("machines.list")).GetProperty("result").GetArrayLength() != 0) throw new Exception("Unexpected initial list");
            if ((await Send("settings.set", new { Scale = -25 })).GetProperty("error").ValueKind != JsonValueKind.String) throw new Exception("Invalid scale accepted");
            if ((await Send("settings.get")).GetProperty("result").GetProperty("Scale").GetInt32() != 100) throw new Exception("Bad preferences");
            if ((await Send("diagnostics")).GetProperty("result").GetProperty("HostRam").GetProperty("Free").GetInt64() <= 0) throw new Exception("No RAM reading");
            if ((await Send("native.open", "Invalid", "")).GetProperty("error").ValueKind != JsonValueKind.String) throw new Exception("Invalid page accepted");
            try
            {
                using var bogus = new MemoryStream([0xff, 0xff, 0xff, 0x7f]);
                await ApiServer.ReadAsync(bogus, token);
                throw new Exception("Oversized input accepted");
            }
            catch (InvalidDataException) { }
        });
        while (!job.IsCompleted) { Application.DoEvents(); Thread.Sleep(10); }
        job.GetAwaiter().GetResult();
        Console.WriteLine("PASS  same-user companion pipe, split writes, validation and diagnostics");
    }
}
