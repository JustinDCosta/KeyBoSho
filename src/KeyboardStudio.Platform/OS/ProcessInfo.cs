using System.Diagnostics;
using System.Runtime.InteropServices;
using static KeyboardStudio.Platform.Native.NativeMethods;

namespace KeyboardStudio.Platform.OS;

/// <param name="ProcessName">Lower-case executable name, e.g. "code.exe".</param>
/// <param name="IsReachable">False when the window belongs to a process with a higher integrity level than
/// the engine (for example an app running as administrator); Windows then withholds its keyboard input
/// from our hook.</param>
public sealed record WindowOwner(nint Window, uint ProcessId, string? ProcessName, string? ImagePath, bool IsReachable);

public static unsafe class ProcessInfo
{
    private const int SECURITY_MANDATORY_MEDIUM_RID = 0x2000;
    private static readonly Lazy<int> s_currentIntegrity = new(() => GetIntegrityLevel(GetCurrentProcess(), ownsHandle: false) ?? SECURITY_MANDATORY_MEDIUM_RID);
    private static readonly Lazy<bool> s_elevated = new(ComputeElevated);

    public static bool IsCurrentProcessElevated => s_elevated.Value;

    public static int CurrentIntegrityLevel => s_currentIntegrity.Value;

    public static uint CurrentSessionId
    {
        get
        {
            ProcessIdToSessionId((uint)Environment.ProcessId, out var id);
            return id;
        }
    }

    public static WindowOwner? GetForegroundOwner() => Describe(GetForegroundWindow());

    public static WindowOwner? Describe(nint hwnd)
    {
        if (hwnd == 0) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return null;

        var path = GetImagePath(pid);
        var name = path is null ? null : Path.GetFileName(path).ToLowerInvariant();

        // UWP apps are hosted in ApplicationFrameHost; the real app owns a child window.
        if (name == "applicationframehost.exe")
        {
            var child = FindChildOfOtherProcess(hwnd, pid);
            if (child != 0)
            {
                GetWindowThreadProcessId(child, out var childPid);
                var childPath = GetImagePath(childPid);
                if (childPath is not null)
                {
                    pid = childPid;
                    path = childPath;
                    name = Path.GetFileName(childPath).ToLowerInvariant();
                }
            }
        }

        return new WindowOwner(hwnd, pid, name, path, IsReachable(pid));
    }

    public static string? GetImagePath(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return null;
        try
        {
            var buffer = stackalloc char[1024];
            uint size = 1024;
            return QueryFullProcessImageNameW(h, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    /// <summary>True when our hook can see keyboard input while this process has focus.</summary>
    public static bool IsReachable(uint pid)
    {
        if (IsCurrentProcessElevated) return true;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return false; // protected/system processes
        var level = GetIntegrityLevel(h, ownsHandle: true);
        // If the token cannot be read the process is more privileged than we are.
        return level is not null && level.Value <= CurrentIntegrityLevel;
    }

    private static int? GetIntegrityLevel(nint process, bool ownsHandle)
    {
        try
        {
            if (!OpenProcessToken(process, TOKEN_QUERY, out var token)) return null;
            try
            {
                GetTokenInformation(token, TokenIntegrityLevel, null, 0, out var needed);
                if (needed == 0) return null;
                var buffer = stackalloc byte[(int)needed];
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, needed, out _)) return null;
                var sid = *(nint*)buffer; // TOKEN_MANDATORY_LABEL.Label.Sid
                var count = *(byte*)GetSidSubAuthorityCount(sid);
                return *(int*)GetSidSubAuthority(sid, (uint)(count - 1));
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            if (ownsHandle) CloseHandle(process);
        }
    }

    private static bool ComputeElevated()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out var token)) return false;
        try
        {
            int elevation;
            return GetTokenInformation(token, TokenElevation, &elevation, sizeof(int), out _) && elevation != 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static nint FindChildOfOtherProcess(nint parent, uint parentPid)
    {
        nint found = 0;
        EnumChildWindows(parent, (child, _) =>
        {
            GetWindowThreadProcessId(child, out var pid);
            if (pid != 0 && pid != parentPid)
            {
                found = child;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    /// <summary>Executable names of processes that currently own a visible main window.</summary>
    public static IReadOnlyList<(string Name, string? Title, string? Path)> RunningApps()
    {
        var result = new Dictionary<string, (string, string?, string?)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.MainWindowHandle == 0 || p.SessionId != CurrentSessionId) continue;
                var path = GetImagePath((uint)p.Id);
                if (path is null) continue;
                var name = Path.GetFileName(path).ToLowerInvariant();
                if (!result.ContainsKey(name)) result[name] = (name, p.MainWindowTitle, path);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ExternalException or NotSupportedException)
            {
            }
            finally
            {
                p.Dispose();
            }
        }

        return result.Values.OrderBy(v => v.Item1).ToList();
    }
}
