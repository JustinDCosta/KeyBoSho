using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KeyboardStudio.Platform.OS;

namespace KeyboardStudio.Platform.Ipc;

/// <summary>Snapshot of the engine's state, returned by the "status" command.</summary>
public sealed class EngineStatus
{
    public int ProcessId { get; set; }
    public string Version { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public bool IsElevated { get; set; }
    public bool HookInstalled { get; set; }
    public int HookReinstalls { get; set; }
    public bool RemappingEnabled { get; set; }
    public bool Paused { get; set; }
    public Guid ActiveProfileId { get; set; }
    public string? ActiveProfileName { get; set; }
    public Guid EffectiveProfileId { get; set; }
    public string? EffectiveProfileName { get; set; }
    public string? MatchedApp { get; set; }
    public string? ForegroundProcess { get; set; }
    public bool ForegroundUnreachable { get; set; }
    public string? SettingsMessage { get; set; }
    public string? StartupMessage { get; set; }
    public string? LastError { get; set; }
    public string SettingsDirectory { get; set; } = "";
}

public sealed class EngineRequest
{
    public string Command { get; set; } = "";
    public string? Argument { get; set; }
}

public sealed class EngineResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public EngineStatus? Status { get; set; }
}

public static class EngineCommands
{
    public const string Status = "status";
    public const string Reload = "reload";
    public const string Shutdown = "shutdown";
    public const string ReinstallHook = "reinstall-hook";
    public const string ApplyStartup = "apply-startup";
}

public static class EngineIpc
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Pipe names are machine-global, so the name includes the session, the user and the settings
    /// directory: test instances with their own settings never collide with the real engine.
    /// </summary>
    public static string PipeName(string settingsDirectory)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? "user";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid + "|" + Path.GetFullPath(settingsDirectory).ToUpperInvariant())), 0, 8);
        return $"KeyboardStudio.Engine.{ProcessInfo.CurrentSessionId}.{hash}";
    }

    /// <summary>Name of the mutex held by a running engine for this settings directory.</summary>
    public static string MutexName(string settingsDirectory) => @"Local\" + PipeName(settingsDirectory);

    public static bool IsEngineRunning(string settingsDirectory)
    {
        try
        {
            using var m = Mutex.OpenExisting(MutexName(settingsDirectory));
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // exists but created by an elevated engine
        }
    }
}

/// <summary>Client side; one connection per request.</summary>
public static class EngineClient
{
    public static async Task<EngineResponse?> SendAsync(string pipeName, string command, string? argument = null, int timeoutMs = 1500, CancellationToken cancel = default)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            cts.CancelAfter(timeoutMs);
            await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
            var request = JsonSerializer.Serialize(new EngineRequest { Command = command, Argument = argument }, EngineIpc.Json);
            var bytes = Encoding.UTF8.GetBytes(request + "\n");
            await pipe.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
            await pipe.FlushAsync(cts.Token).ConfigureAwait(false);

            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            return line is null ? null : JsonSerializer.Deserialize<EngineResponse>(line, EngineIpc.Json);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static async Task<EngineStatus?> GetStatusAsync(string pipeName, int timeoutMs = 1500, CancellationToken cancel = default) =>
        (await SendAsync(pipeName, EngineCommands.Status, null, timeoutMs, cancel).ConfigureAwait(false))?.Status;
}

/// <summary>Named-pipe server. The ACL admits only the current user, even when the engine is elevated.</summary>
public sealed class EngineServer : IDisposable
{
    private readonly string _pipeName;
    private readonly Func<EngineRequest, EngineResponse> _handler;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    public EngineServer(string pipeName, Func<EngineRequest, EngineResponse> handler)
    {
        _pipeName = pipeName;
        _handler = handler;
        _loop = Task.Run(LoopAsync);
    }

    public event Action<Exception>? Error;

    private PipeSecurity CreateSecurity()
    {
        var security = new PipeSecurity();
        var user = WindowsIdentity.GetCurrent().User!;
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private async Task LoopAsync()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 0, 0, CreateSecurity());
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(() => HandleAsync(connected, token), token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
                try { await Task.Delay(250, token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        await using var _ = pipe.ConfigureAwait(false);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(5000);
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            EngineResponse response;
            try
            {
                var request = line is null ? null : JsonSerializer.Deserialize<EngineRequest>(line, EngineIpc.Json);
                response = request is null ? new EngineResponse { Error = "empty request" } : _handler(request);
            }
            catch (Exception ex)
            {
                response = new EngineResponse { Error = ex.Message };
            }

            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, EngineIpc.Json) + "\n");
            await pipe.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
            await pipe.FlushAsync(cts.Token).ConfigureAwait(false);
            pipe.WaitForPipeDrain();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop.Wait(1000); } catch (AggregateException) { }
        _cts.Dispose();
    }
}
