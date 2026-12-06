using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using AntiPilot.Models;
using Microsoft.Win32.SafeHandles;

namespace AntiPilot.Services;

public static class PipeIdentity
{
    public static string GetPipeName()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var sanitized = new string(sid.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        return $"AntiPilot.Pipe.{sanitized}";
    }

    public static string GetMutexName()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var sanitized = new string(sid.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        return $@"Local\AntiPilot.SingleInstance.{sanitized}";
    }
}

public sealed class PipeServer : IDisposable
{
    private readonly string _pipeName;
    private readonly Func<PipeRequest, PipeResponse> _handler;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenTask;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public PipeServer(Func<PipeRequest, PipeResponse> handler)
    {
        _pipeName = PipeIdentity.GetPipeName();
        _handler = handler;
    }

    public void Start()
    {
        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreateServerPipeStream(_pipeName);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var accepted = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(accepted, ct), ct);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch
            {
                server?.Dispose();
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
        }
    }

    private static NamedPipeServerStream CreateServerPipeStream(string pipeName)
    {
        var user = WindowsIdentity.GetCurrent().User;
        if (user != null)
        {
            // Restrict DACL to the current user and set Medium Mandatory Label (ME) so non-elevated
            // MCP clients can still talk to AntiPilot when AntiPilot is restarted as Administrator.
            string sddl = $"D:(A;;GA;;;{user.Value})S:(ML;;NW;;;ME)";
            if (PipeNative.ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out IntPtr pSd, out _))
            {
                try
                {
                    var sa = new PipeNative.SECURITY_ATTRIBUTES
                    {
                        nLength = Marshal.SizeOf<PipeNative.SECURITY_ATTRIBUTES>(),
                        lpSecurityDescriptor = pSd,
                        bInheritHandle = false
                    };

                    SafePipeHandle handle = PipeNative.CreateNamedPipeW(
                        $@"\\.\pipe\{pipeName}",
                        PipeNative.PIPE_ACCESS_DUPLEX | PipeNative.FILE_FLAG_OVERLAPPED,
                        PipeNative.PIPE_TYPE_BYTE | PipeNative.PIPE_READMODE_BYTE | PipeNative.PIPE_WAIT,
                        255,
                        4 * 1024 * 1024,
                        65536,
                        0,
                        ref sa);

                    if (!handle.IsInvalid)
                    {
                        return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
                    }
                    handle.Dispose();
                }
                finally
                {
                    PipeNative.LocalFree(pSd);
                }
            }
        }

        var security = new PipeSecurity();
        if (user != null)
        {
            security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 65536,
            outBufferSize: 4 * 1024 * 1024,
            security);
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

            string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
                return;

            PipeResponse response;
            try
            {
                var req = JsonSerializer.Deserialize<PipeRequest>(line, JsonOptions)
                          ?? throw new InvalidOperationException("Invalid pipe request.");
                response = _handler(req);
            }
            catch (Exception ex)
            {
                response = new PipeResponse { Ok = false, Error = ex.Message };
            }

            string json = JsonSerializer.Serialize(response);
            await writer.WriteLineAsync(json.AsMemory(), ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listenTask?.Wait(500); } catch { }
        _cts.Dispose();
    }

    private static class PipeNative
    {
        public const uint PIPE_ACCESS_DUPLEX = 0x00000003;
        public const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        public const uint PIPE_TYPE_BYTE = 0x00000000;
        public const uint PIPE_READMODE_BYTE = 0x00000000;
        public const uint PIPE_WAIT = 0x00000000;

        [StructLayout(LayoutKind.Sequential)]
        public struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            public bool bInheritHandle;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
            string StringSecurityDescriptor,
            uint StringSDRevision,
            out IntPtr SecurityDescriptor,
            out uint SecurityDescriptorSize);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafePipeHandle CreateNamedPipeW(
            string lpName,
            uint dwOpenMode,
            uint dwPipeMode,
            uint nMaxInstances,
            uint nOutBufferSize,
            uint nInBufferSize,
            uint nDefaultTimeOut,
            ref SECURITY_ATTRIBUTES lpSecurityAttributes);

        [DllImport("kernel32.dll")]
        public static extern IntPtr LocalFree(IntPtr hMem);
    }
}

public static class PipeClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static bool TrySendIfRunning(string action, object? args = null, int timeoutMs = 600)
    {
        try
        {
            var resp = SendInternal(action, args, timeoutMs);
            return resp.Ok;
        }
        catch
        {
            return false;
        }
    }

    public static PipeResponse SendOrAutoLaunch(string action, object? args = null, int timeoutMs = 15000)
    {
        try
        {
            return SendInternal(action, args, 1000);
        }
        catch (TimeoutException)
        {
            EnsureTrayAppRunning();
            return SendInternal(action, args, timeoutMs);
        }
        catch (IOException)
        {
            EnsureTrayAppRunning();
            return SendInternal(action, args, timeoutMs);
        }
    }

    private static PipeResponse SendInternal(string action, object? args, int connectTimeoutMs)
    {
        using var client = new NamedPipeClientStream(
            ".",
            PipeIdentity.GetPipeName(),
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        client.Connect(connectTimeoutMs);

        var payload = new
        {
            Action = action,
            Params = args ?? new { }
        };

        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);

        writer.WriteLine(JsonSerializer.Serialize(payload));
        string? line = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(line))
        {
            return new PipeResponse { Ok = false, Error = "Empty response from AntiPilot desktop host." };
        }

        return JsonSerializer.Deserialize<PipeResponse>(line, JsonOptions)
               ?? new PipeResponse { Ok = false, Error = "Failed to parse AntiPilot desktop host response." };
    }

    private static void EnsureTrayAppRunning()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            throw new InvalidOperationException("Cannot locate AntiPilot executable to start tray host.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = "--tray",
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory
        };
        Process.Start(psi);

        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            Thread.Sleep(150);
            try
            {
                using var probe = new NamedPipeClientStream(".", PipeIdentity.GetPipeName(), PipeDirection.InOut);
                probe.Connect(250);
                using var writer = new StreamWriter(probe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(probe, Encoding.UTF8, leaveOpen: true);
                writer.WriteLine(JsonSerializer.Serialize(new { Action = "ping", Params = new { } }));
                reader.ReadLine();
                return;
            }
            catch
            {
                // Still starting up
            }
        }

        throw new TimeoutException("Timed out waiting for AntiPilot tray host to start.");
    }
}
