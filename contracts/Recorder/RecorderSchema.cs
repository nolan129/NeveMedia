using System.Text.Json;
using System.Text.RegularExpressions;

namespace NeveMedia.Recorder.Protocol;

/// <summary>Offline validator for the JSON Schema vocabulary used by the bundled control contract.</summary>
public static class RecorderSchema
{
    private static readonly JsonDocument Document = JsonDocument.Parse(typeof(RecorderSchema).Assembly
        .GetManifestResourceStream("recorder-control-v1.schema.json") ?? throw new InvalidOperationException("Missing recorder schema"));
    private static readonly Dictionary<string, Regex> Patterns = new();
    private static readonly object PatternLock = new();

    public static void Validate(JsonElement value)
    {
        if (!Matches(value, Document.RootElement)) throw new ProtocolException("SchemaViolation", "Message does not match recorder-control-v1.schema.json");
    }

    private static bool Matches(JsonElement value, JsonElement schema)
    {
        if (schema.TryGetProperty("$ref", out var reference))
            return Matches(value, Document.RootElement.GetProperty("$defs").GetProperty(reference.GetString()![8..]));
        if (schema.TryGetProperty("anyOf", out var anyOf) && !anyOf.EnumerateArray().Any(s => Matches(value, s))) return false;
        if (schema.TryGetProperty("allOf", out var allOf) && !allOf.EnumerateArray().All(s => Matches(value, s))) return false;
        if (schema.TryGetProperty("if", out var condition) && Matches(value, condition) && schema.TryGetProperty("then", out var then) && !Matches(value, then)) return false;
        if (schema.TryGetProperty("const", out var constant) && !JsonElement.DeepEquals(value, constant)) return false;
        if (schema.TryGetProperty("enum", out var choices) && !choices.EnumerateArray().Any(v => JsonElement.DeepEquals(value, v))) return false;
        if (schema.TryGetProperty("type", out var type))
        {
            bool valid = type.GetString() switch
            {
                "object" => value.ValueKind == JsonValueKind.Object,
                "array" => value.ValueKind == JsonValueKind.Array,
                "string" => value.ValueKind == JsonValueKind.String,
                "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
                "number" => value.ValueKind == JsonValueKind.Number,
                "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "null" => value.ValueKind == JsonValueKind.Null,
                _ => throw new InvalidOperationException("Unsupported schema type")
            };
            if (!valid) return false;
        }
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var required) && required.EnumerateArray().Any(p => !value.TryGetProperty(p.GetString()!, out _))) return false;
            bool hasProperties = schema.TryGetProperty("properties", out var properties);
            foreach (var property in value.EnumerateObject())
            {
                if (hasProperties && properties.TryGetProperty(property.Name, out var child))
                {
                    if (!Matches(property.Value, child)) return false;
                }
                else if (schema.TryGetProperty("additionalProperties", out var extra) && extra.ValueKind == JsonValueKind.False) return false;
            }
        }
        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items) && !value.EnumerateArray().All(v => Matches(v, items))) return false;
        if (value.ValueKind == JsonValueKind.String)
        {
            string text = value.GetString()!;
            if (schema.TryGetProperty("minLength", out var minLength) && text.Length < minLength.GetInt32()) return false;
            if (schema.TryGetProperty("pattern", out var pattern))
            {
                Regex regex;
                lock (PatternLock)
                {
                    string key = pattern.GetString()!;
                    if (!Patterns.TryGetValue(key, out regex!))
                        Patterns[key] = regex = new Regex(key, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                }
                if (!regex.IsMatch(text)) return false;
            }
        }
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetDecimal(out decimal number)) return false;
            if (schema.TryGetProperty("minimum", out var minimum) && number < minimum.GetDecimal()) return false;
            if (schema.TryGetProperty("maximum", out var maximum) && number > maximum.GetDecimal()) return false;
        }
        return true;
    }
}
