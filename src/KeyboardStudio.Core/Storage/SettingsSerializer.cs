using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;

namespace KeyboardStudio.Core.Storage;

/// <summary>Writes key codes as readable ids ("CapsLock") and accepts ids or numbers when reading.</summary>
public sealed class KeyCodeJsonConverter : JsonConverter<ushort>
{
    public override ushort Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number) return reader.GetUInt16();
        var text = reader.GetString();
        return KeyCatalog.TryParse(text, out var code)
            ? code
            : throw new JsonException($"Unknown key '{text}'.");
    }

    public override void Write(Utf8JsonWriter writer, ushort value, JsonSerializerOptions options) =>
        writer.WriteStringValue(KeyCatalog.IdOf(value));
}

/// <summary>Writes chords as "Ctrl+Shift+K".</summary>
public sealed class KeyChordJsonConverter : JsonConverter<KeyChord>
{
    public override KeyChord? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        var text = reader.GetString();
        return KeyChord.TryParse(text, out var chord)
            ? chord
            : throw new JsonException($"Invalid key combination '{text}'.");
    }

    public override void Write(Utf8JsonWriter writer, KeyChord value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToId());
}

public static class SettingsSerializer
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        o.Converters.Add(new JsonStringEnumConverter());
        o.Converters.Add(new KeyChordJsonConverter());
        return o;
    }

    public static string Serialize(SettingsDocument doc) => JsonSerializer.Serialize(doc, Options);

    public static SettingsDocument Deserialize(string json)
    {
        var doc = JsonSerializer.Deserialize<SettingsDocument>(json, Options)
                  ?? throw new JsonException("Settings file is empty.");
        doc.Normalize();
        return doc;
    }
}
