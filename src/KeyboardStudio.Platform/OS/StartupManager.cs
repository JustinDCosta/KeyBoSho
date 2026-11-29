using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace KeyboardStudio.Platform.OS;

/// <summary>
/// Starts the engine at sign-in. Normal mode uses the per-user Run key (no admin needed).
/// Elevated mode uses a scheduled task with "run with highest privileges" so the engine starts as
/// administrator without a UAC prompt; creating or deleting that task requires elevation.
/// </summary>
public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunValueName = "KeyboardStudio";
    public const string TaskName = "Keyboard Studio Engine (elevated)";
    public const string StartupArgument = "--startup";

    public static string? GetRunKeyCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunValueName) as string;
    }

    public static bool IsRunKeyRegistered => GetRunKeyCommand() is not null;

    public static void RegisterRunKey(string enginePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        key.SetValue(RunValueName, $"\"{enginePath}\" {StartupArgument}", RegistryValueKind.String);
    }

    public static void UnregisterRunKey()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(RunValueName, throwOnMissingValue: false);
    }

    public static bool ElevatedTaskExists() => RunSchtasks($"/Query /TN \"{TaskName}\"", out _) == 0;

    /// <summary>Creates the logon task. The calling process must be elevated.</summary>
    public static void CreateElevatedTask(string enginePath)
    {
        var user = WindowsIdentity.GetCurrent();
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var sid = user.User!.Value;
        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(ns + "Task", new XAttribute("version", "1.2"),
                new XElement(ns + "RegistrationInfo",
                    new XElement(ns + "Description", "Starts the Keyboard Studio engine with administrator rights at sign-in so key remapping also works in apps running as administrator.")),
                new XElement(ns + "Triggers",
                    new XElement(ns + "LogonTrigger",
                        new XElement(ns + "Enabled", "true"),
                        new XElement(ns + "UserId", sid))),
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal", new XAttribute("id", "Author"),
                        new XElement(ns + "UserId", sid),
                        new XElement(ns + "LogonType", "InteractiveToken"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "AllowHardTerminate", "true"),
                    new XElement(ns + "StartWhenAvailable", "false"),
                    new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(ns + "IdleSettings",
                        new XElement(ns + "StopOnIdleEnd", "false"),
                        new XElement(ns + "RestartOnIdle", "false")),
                    new XElement(ns + "AllowStartOnDemand", "true"),
                    new XElement(ns + "Enabled", "true"),
                    new XElement(ns + "Hidden", "false"),
                    new XElement(ns + "RunOnlyIfIdle", "false"),
                    new XElement(ns + "WakeToRun", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(ns + "Priority", "4")),
                new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                    new XElement(ns + "Exec",
                        new XElement(ns + "Command", enginePath),
                        new XElement(ns + "Arguments", StartupArgument)))));

        var file = Path.Combine(Path.GetTempPath(), $"ks-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, doc.Declaration + Environment.NewLine + doc.Root, Encoding.Unicode);
            var code = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F", out var output);
            if (code != 0) throw new InvalidOperationException($"Could not create the startup task: {output.Trim()}");
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    /// <summary>Deletes the logon task. The calling process must be elevated.</summary>
    public static void DeleteElevatedTask()
    {
        if (!ElevatedTaskExists()) return;
        var code = RunSchtasks($"/Delete /TN \"{TaskName}\" /F", out var output);
        if (code != 0) throw new InvalidOperationException($"Could not remove the startup task: {output.Trim()}");
    }

    /// <summary>
    /// Brings registration in line with the settings as far as the current privileges allow and
    /// returns a message when something could not be applied.
    /// </summary>
    public static string? Apply(bool startWithWindows, bool runElevated, string enginePath)
    {
        try
        {
            var elevated = ProcessInfo.IsCurrentProcessElevated;
            if (!startWithWindows)
            {
                UnregisterRunKey();
                // Only an elevated engine can remove the task; avoid spawning schtasks otherwise.
                if (elevated && ElevatedTaskExists()) DeleteElevatedTask();
                return null;
            }

            if (runElevated)
            {
                if (!ElevatedTaskExists())
                {
                    if (!elevated) return "Start the engine as administrator once to register elevated startup.";
                    CreateElevatedTask(enginePath);
                }

                UnregisterRunKey();
                return null;
            }

            RegisterRunKey(enginePath);
            if (elevated && ElevatedTaskExists()) DeleteElevatedTask();
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or IOException or Win32Exception)
        {
            return ex.Message;
        }
    }

    private static int RunSchtasks(string arguments, out string output)
    {
        var psi = new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(15000))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            output = "schtasks timed out";
            return -1;
        }

        output = stdout.Result + stderr.Result;
        return p.ExitCode;
    }
}

public static class Elevation
{
    private const int ErrorCancelled = 1223;

    /// <summary>Starts a process with the "runas" verb. Returns false if the user declined the UAC prompt.</summary>
    public static bool TryStartElevated(string exe, string arguments, out string? error)
    {
        error = null;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(exe),
            });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            error = "Administrator permission was not granted.";
            return false;
        }
        catch (Win32Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
