using System.Text.Json;
using System.Text.Json.Nodes;
using KeyboardStudio.Core.Model;

namespace KeyboardStudio.Core.Storage;

public sealed record ImportResult(IReadOnlyList<Profile> Imported, IReadOnlyList<string> Notes);

/// <summary>Import and export of profiles as standalone JSON files (*.kbprofile.json).</summary>
public static class ProfileExchange
{
    public const string Format = "keyboard-studio-profiles";
    public const int Version = 1;
    public const string FileExtension = ".kbprofile.json";

    private sealed class Envelope
    {
        public string Format { get; set; } = ProfileExchange.Format;
        public int Version { get; set; } = ProfileExchange.Version;
        public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.Now;
        public List<Profile> Profiles { get; set; } = [];
    }

    public static string Export(IEnumerable<Profile> profiles)
    {
        var envelope = new Envelope { Profiles = profiles.ToList() };
        return JsonSerializer.Serialize(envelope, SettingsSerializer.Options);
    }

    /// <summary>
    /// Parses exported profiles (or a full settings.json) and adds them to <paramref name="target"/> with fresh
    /// ids. Profile references inside imported "Switch profile" actions are re-pointed to the new ids.
    /// </summary>
    public static ImportResult Import(string json, SettingsDocument target)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The file is not valid JSON: {ex.Message}", ex);
        }

        if (root is not JsonObject obj)
            throw new InvalidDataException("The file does not contain Keyboard Studio profiles.");

        var format = obj["format"]?.GetValue<string>();
        if (format is not null && format != Format)
            throw new InvalidDataException($"Unsupported file format '{format}'.");

        var version = obj["version"]?.GetValue<int>() ?? Version;
        if (version > Version)
            throw new InvalidDataException("This file was created by a newer version of Keyboard Studio.");

        var profilesNode = obj["profiles"] as JsonArray;
        if (profilesNode is null && obj["keyRemaps"] is not null)
            profilesNode = new JsonArray(obj.DeepClone()); // a bare profile object

        if (profilesNode is null || profilesNode.Count == 0)
            throw new InvalidDataException("The file does not contain any profiles.");

        List<Profile> parsed;
        try
        {
            parsed = profilesNode.Deserialize<List<Profile>>(SettingsSerializer.Options) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"A profile in the file is invalid: {ex.Message}", ex);
        }

        var notes = new List<string>();
        var idMap = new Dictionary<Guid, Guid>();
        var imported = new List<Profile>();
        foreach (var p in parsed.Where(p => p is not null))
        {
            p.Normalize();
            var newId = Guid.NewGuid();
            idMap[p.Id] = newId;
            p.Id = newId;
            foreach (var r in p.KeyRemaps) r.Id = Guid.NewGuid();
            foreach (var s in p.Shortcuts) s.Id = Guid.NewGuid();

            var name = UniqueName(p.Name, target.Profiles.Select(x => x.Name).Concat(imported.Select(x => x.Name)));
            if (name != p.Name) notes.Add($"Renamed \"{p.Name}\" to \"{name}\" because a profile with that name already exists.");
            p.Name = name;
            imported.Add(p);
        }

        foreach (var s in imported.SelectMany(p => p.Shortcuts))
        {
            if (s.Action.Kind != ActionKind.SwitchProfile || s.Action.ProfileId is not Guid old) continue;
            if (idMap.TryGetValue(old, out var mapped)) s.Action.ProfileId = mapped;
            else if (target.FindProfile(old) is null) notes.Add($"Shortcut {s.Trigger} switches to a profile that is not part of this file; choose a new target.");
        }

        target.Profiles.AddRange(imported);
        return new ImportResult(imported, notes);
    }

    public static string UniqueName(string desired, IEnumerable<string> existing)
    {
        var taken = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(desired)) return desired;
        for (var i = 2; ; i++)
        {
            var candidate = $"{desired} ({i})";
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    /// <summary>Deep copy of a profile with new ids, used for "Duplicate".</summary>
    public static Profile Duplicate(Profile source, IEnumerable<string> existingNames)
    {
        var json = JsonSerializer.Serialize(source, SettingsSerializer.Options);
        var copy = JsonSerializer.Deserialize<Profile>(json, SettingsSerializer.Options)!;
        copy.Id = Guid.NewGuid();
        foreach (var r in copy.KeyRemaps) r.Id = Guid.NewGuid();
        foreach (var s in copy.Shortcuts) s.Id = Guid.NewGuid();
        copy.Applications.Clear();
        copy.Name = UniqueName($"{source.Name} copy", existingNames);
        copy.Normalize();
        return copy;
    }
}
