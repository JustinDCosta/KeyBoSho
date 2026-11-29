namespace KeyboardStudio.Platform.OS;

public static class AppPaths
{
    public const string AppExeName = "KeyboardStudio.exe";
    public const string EngineExeName = "KeyboardStudio.Engine.exe";

    public static string BaseDirectory => AppContext.BaseDirectory;

    public static string EngineExecutable => Path.Combine(BaseDirectory, EngineExeName);

    public static string AppExecutable => Path.Combine(BaseDirectory, AppExeName);

    public static string LogDirectory
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyboardStudio", "logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}

/// <summary>
/// Minimal file log written by a background thread, so callers (including the keyboard hook
/// thread) never wait for disk I/O. It records engine lifecycle events and errors only; it never
/// records which keys were pressed.
/// </summary>
public sealed class FileLog
{
    private const long MaxBytes = 1024 * 1024;
    private readonly string _path;
    private readonly System.Collections.Concurrent.BlockingCollection<string> _queue = new(1000);

    public FileLog(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        new Thread(WriteLoop) { IsBackground = true, Name = "KeyboardStudio.Log", Priority = ThreadPriority.BelowNormal }.Start();
    }

    public string FilePath => _path;

    public void Info(string message) => Enqueue("INFO ", message);

    public void Warn(string message) => Enqueue("WARN ", message);

    public void Error(string message, Exception? ex = null) => Enqueue("ERROR", ex is null ? message : $"{message}: {ex}");

    /// <summary>Waits briefly for queued lines to be written (used before exit).</summary>
    public void Flush(int timeoutMs = 1000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (_queue.Count > 0 && sw.ElapsedMilliseconds < timeoutMs) Thread.Sleep(10);
        Thread.Sleep(20);
    }

    private void Enqueue(string level, string message) =>
        _queue.TryAdd($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{Environment.ProcessId}] {message}{Environment.NewLine}");

    private void WriteLoop()
    {
        foreach (var line in _queue.GetConsumingEnumerable())
        {
            try
            {
                var info = new FileInfo(_path);
                if (info.Exists && info.Length > MaxBytes) File.Move(_path, _path + ".1", overwrite: true);
                File.AppendAllText(_path, line);
            }
            catch (IOException)
            {
                // Logging must never break the engine.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
