using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KeyboardStudio.Core.Model;

namespace KeyboardStudio.Core.Storage;

public enum LoadStatus
{
    Loaded,
    CreatedDefault,
    RecoveredFromBackup,
    ResetAfterCorruption,
}

public sealed record LoadResult(SettingsDocument Document, LoadStatus Status, string? Message);

/// <summary>
/// Persists <see cref="SettingsDocument"/> as JSON. Writes are atomic (temp file + replace) and keep
/// the previous good version as settings.json.bak. A named mutex serialises writers across the app
/// and engine processes.
/// </summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.json";
    private const string HomeVariable = "KEYBOARDSTUDIO_HOME";

    public SettingsStore(string directory)
    {
        Directory = Path.GetFullPath(directory);
        FilePath = Path.Combine(Directory, FileName);
        BackupPath = FilePath + ".bak";
        MutexName = @"Local\KeyboardStudio.Settings." + Hash(Directory);
    }

    public string Directory { get; }

    public string FilePath { get; }

    public string BackupPath { get; }

    public string MutexName { get; }

    /// <summary>%APPDATA%\KeyboardStudio, or the KEYBOARDSTUDIO_HOME environment variable when set.</summary>
    public static string DefaultDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(HomeVariable);
            return !string.IsNullOrWhiteSpace(overridden)
                ? overridden
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KeyboardStudio");
        }
    }

    public static SettingsStore CreateDefault() => new(DefaultDirectory);

    public DateTime LastWriteTimeUtc => File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue;

    public LoadResult Load()
    {
        System.IO.Directory.CreateDirectory(Directory);

        if (!File.Exists(FilePath))
        {
            if (TryRead(BackupPath, out var fromBackup, out _))
                return new LoadResult(fromBackup!, LoadStatus.RecoveredFromBackup, "Settings file was missing and was restored from the backup.");
            return new LoadResult(SettingsDocument.CreateDefault(), LoadStatus.CreatedDefault, null);
        }

        if (TryRead(FilePath, out var doc, out var error))
            return new LoadResult(doc!, LoadStatus.Loaded, null);

        // Keep the unreadable file so nothing the user wrote is lost.
        var corruptCopy = Path.Combine(Directory, $"settings.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        try { File.Copy(FilePath, corruptCopy, overwrite: true); } catch (IOException) { }

        if (TryRead(BackupPath, out var backup, out _))
            return new LoadResult(backup!, LoadStatus.RecoveredFromBackup,
                $"Settings could not be read ({error}). The last good version was restored; the unreadable file was saved as {Path.GetFileName(corruptCopy)}.");

        return new LoadResult(SettingsDocument.CreateDefault(), LoadStatus.ResetAfterCorruption,
            $"Settings could not be read ({error}) and no backup was available. Defaults were loaded; the unreadable file was saved as {Path.GetFileName(corruptCopy)}.");
    }

    public void Save(SettingsDocument doc)
    {
        using var guard = Lock();
        SaveUnlocked(doc);
    }

    /// <summary>Atomically re-reads the latest file, applies <paramref name="mutate"/> and saves it.</summary>
    public SettingsDocument Update(Action<SettingsDocument> mutate)
    {
        using var guard = Lock();
        var current = Load().Document;
        mutate(current);
        current.Normalize();
        SaveUnlocked(current);
        return current;
    }

    /// <summary>Writes a timestamped copy of the current settings (used before destructive operations).</summary>
    public string CreateSnapshot(string reason)
    {
        using var guard = Lock();
        System.IO.Directory.CreateDirectory(SnapshotDirectory);
        var path = Path.Combine(SnapshotDirectory, $"settings-{DateTime.Now:yyyyMMdd-HHmmss}-{reason}.json");
        var doc = Load().Document;
        File.WriteAllText(path, SettingsSerializer.Serialize(doc), new UTF8Encoding(false));
        return path;
    }

    public string SnapshotDirectory => Path.Combine(Directory, "backups");

    /// <summary>Validates a settings file (e.g. a snapshot) and makes it the current settings.</summary>
    public SettingsDocument RestoreFrom(string path)
    {
        using var guard = Lock();
        if (!TryRead(path, out var doc, out var error))
            throw new InvalidDataException($"The file could not be read: {error}");
        SaveUnlocked(doc!);
        return doc!;
    }

    private void SaveUnlocked(SettingsDocument doc)
    {
        System.IO.Directory.CreateDirectory(Directory);
        doc.SchemaVersion = SettingsDocument.CurrentSchemaVersion;
        var json = SettingsSerializer.Serialize(doc);
        var temp = FilePath + ".tmp";

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                WriteDurably(temp, json);
                if (File.Exists(FilePath))
                    File.Replace(temp, FilePath, null, ignoreMetadataErrors: true);
                else
                    File.Move(temp, FilePath);

                // The backup always mirrors the latest good save, so recovery from a corrupted
                // settings file never goes back in time.
                WriteDurably(BackupPath + ".tmp", json);
                File.Move(BackupPath + ".tmp", BackupPath, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 8)
            {
                Thread.Sleep(25 * (attempt + 1));
            }
            catch (UnauthorizedAccessException) when (attempt < 8)
            {
                Thread.Sleep(25 * (attempt + 1));
            }
        }
    }

    private static void WriteDurably(string path, string content)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        using var writer = new StreamWriter(fs, new UTF8Encoding(false));
        writer.Write(content);
    }

    private static bool TryRead(string path, out SettingsDocument? doc, out string? error)
    {
        doc = null;
        error = null;
        if (!File.Exists(path))
        {
            error = "file not found";
            return false;
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                string json;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(fs, Encoding.UTF8))
                {
                    json = reader.ReadToEnd();
                }

                doc = SettingsSerializer.Deserialize(json);
                return true;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or InvalidOperationException or FormatException)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    private MutexGuard Lock() => new(MutexName);

    private static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToUpperInvariant()));
        return Convert.ToHexString(bytes, 0, 8);
    }

    private readonly struct MutexGuard : IDisposable
    {
        private readonly Mutex _mutex;
        private readonly bool _owned;

        public MutexGuard(string name)
        {
            _mutex = new Mutex(false, name);
            try
            {
                _owned = _mutex.WaitOne(TimeSpan.FromSeconds(5));
            }
            catch (AbandonedMutexException)
            {
                _owned = true; // previous owner died; we now own it
            }
        }

        public void Dispose()
        {
            if (_owned) _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }
}
