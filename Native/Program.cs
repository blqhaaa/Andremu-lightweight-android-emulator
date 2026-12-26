using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Andremu;

internal static class Program
{
    internal static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Andremu");
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var benchmark = args.Length == 2 && args[0] == "--benchmark";
            var root = benchmark ? Path.GetFullPath(args[1]) : Root;
            using var unique = new Mutex(true, benchmark ? null : @"Local\Andremu.UI.2", out var owner);
            if (!owner) { Forward(args); return; }
            using var shell = new Shell(new Store(root), benchmark ? [] : args, benchmark);
            using var exit = new CancellationTokenSource();
            shell.Shown += (_, _) => { _ = ListenAsync(shell, exit.Token, benchmark ? Pipe + ".bench." + Environment.ProcessId : Pipe); };
            Application.Run(shell);
            exit.Cancel();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "ANDREMU", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    // Only the current user can request activation or launch a validated package ID.
    static string Pipe { get { using var self = Process.GetCurrentProcess(); return "Andremu.UI.2." + self.SessionId; } }
    static void Forward(string[] args)
    {
        using var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        pipe.Connect(2000);
        pipe.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(args) + "\n"));
    }
    static async Task ListenAsync(Shell shell, CancellationToken token, string pipeName)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(2000);
                var buf = new byte[1024];
                var count = 0;
                while (count < buf.Length)
                {
                    int n = await server.ReadAsync(buf.AsMemory(count), timeout.Token);
                    if (n == 0) break;
                    count += n;
                    if (buf[count - 1] == '\n') break;
                }
                if (count is > 0 and < 1024 && JsonSerializer.Deserialize<string[]>(buf.AsSpan(0, count)) is { } request)
                    shell.OpenRequest(request);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or UnauthorizedAccessException)
            {
                if (!token.IsCancellationRequested) await Task.Delay(500);
            }
        }
    }
}

