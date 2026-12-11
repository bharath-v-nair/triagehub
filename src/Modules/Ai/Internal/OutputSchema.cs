using System.Text.Json;
using System.Text.Json.Nodes;

namespace TriageHub.Modules.Ai.Internal;

internal enum SchemaErrorKind
{
    Type,
    Required,
    UnknownField,
    Enum,
    Minimum,
    Maximum,
    MinLength,
    MaxLength,
    MaxItems,
}

/// <summary>
/// One schema error. <paramref name="Path"/> names only schema-defined fields; an unknown field is reported on its parent,
/// so a name the model invented never reaches a log.
/// </summary>
internal sealed record SchemaError(string Path, SchemaErrorKind Kind);

/// <summary>
/// A JSON Schema (2020-12 keywords) validator for the subset our output schemas use. It refuses, at load, a schema with a
/// keyword it does not enforce, and any object that allows extra fields, so a schema never promises more than is checked.
/// Written here rather than taken from a library: the common .NET validator moved to a paid-maintenance licence (ADR 0029).
/// </summary>
internal sealed class OutputSchema
{
    private static readonly HashSet<string> Enforced =
        ["type", "properties", "required", "additionalProperties", "enum", "minimum", "maximum", "minLength", "maxLength", "items", "maxItems"];

    private static readonly HashSet<string> Annotations = ["$schema", "title", "description"];

    private OutputSchema(JsonObject root) => Root = root;

    /// <summary>The schema as sent to the provider (as a format hint; this class is the real check).</summary>
    public JsonObject Root { get; }

    public static OutputSchema Parse(JsonNode schema)
    {
        CheckSupported(schema.AsObject(), "$");
        return new OutputSchema(schema.AsObject());
    }

    public IReadOnlyList<SchemaError> Validate(JsonNode? value)
    {
        var errors = new List<SchemaError>();
        Check(Root, value, "$", errors);
        return errors;
    }

    private static void CheckSupported(JsonObject schema, string path)
    {
        foreach (var keyword in schema.Select(p => p.Key).Where(k => !Enforced.Contains(k) && !Annotations.Contains(k)))
        {
            throw new InvalidOperationException($"Output schema keyword '{keyword}' at {path} is not enforced by the validator.");
        }

        if (Types(schema).Contains("object") && schema["additionalProperties"]?.GetValueKind() != JsonValueKind.False)
        {
            throw new InvalidOperationException($"Output schema object at {path} must set additionalProperties to false.");
        }

        foreach (var (name, child) in schema["properties"]?.AsObject() ?? [])
        {
            CheckSupported(child!.AsObject(), $"{path}.{name}");
        }

        if (schema["items"] is JsonObject items)
        {
            CheckSupported(items, $"{path}[]");
        }
    }

    private static void Check(JsonObject schema, JsonNode? value, string path, List<SchemaError> errors)
    {
        if (!Types(schema).Contains(TypeOf(value)) && !(TypeOf(value) == "integer" && Types(schema).Contains("number")))
        {
            errors.Add(new SchemaError(path, SchemaErrorKind.Type));
            return;
        }

        if (schema["enum"] is JsonArray allowed && !allowed.Any(a => JsonNode.DeepEquals(a, value)))
        {
            errors.Add(new SchemaError(path, SchemaErrorKind.Enum));
        }

        switch (value)
        {
            case JsonObject obj:
                CheckObject(schema, obj, path, errors);
                break;
            case JsonArray array:
                if (schema["maxItems"]?.GetValue<int>() is { } maxItems && array.Count > maxItems)
                {
                    errors.Add(new SchemaError(path, SchemaErrorKind.MaxItems));
                }

                for (var i = 0; i < array.Count && schema["items"] is JsonObject items; i++)
                {
                    Check(items, array[i], $"{path}[{i}]", errors);
                }

                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.Number:
                if (!v.TryGetValue<decimal>(out var number))
                {
                    errors.Add(new SchemaError(path, SchemaErrorKind.Type));
                    break;
                }

                if (schema["minimum"]?.GetValue<decimal>() is { } min && number < min)
                {
                    errors.Add(new SchemaError(path, SchemaErrorKind.Minimum));
                }

                if (schema["maximum"]?.GetValue<decimal>() is { } max && number > max)
                {
                    errors.Add(new SchemaError(path, SchemaErrorKind.Maximum));
                }

                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                var length = v.GetValue<string>().Length;
                if (schema["minLength"]?.GetValue<int>() is { } minLength && length < minLength)
                {
                    errors.Add(new SchemaError(path, SchemaErrorKind.MinLength));
                }

                if (schema["maxLength"]?.GetValue<int>() is { } maxLength && length > maxLength)
                {
                    errors.Add(new SchemaError(path, SchemaErrorKind.MaxLength));
                }

                break;
        }
    }

    private static void CheckObject(JsonObject schema, JsonObject obj, string path, List<SchemaError> errors)
    {
        var properties = schema["properties"]?.AsObject();
        foreach (var required in schema["required"]?.AsArray().Select(r => r!.GetValue<string>()) ?? [])
        {
            if (!obj.ContainsKey(required))
            {
                errors.Add(new SchemaError(path, SchemaErrorKind.Required));
            }
        }

        foreach (var (name, child) in obj)
        {
            if (properties?[name] is JsonObject childSchema)
            {
                Check(childSchema, child, $"{path}.{name}", errors);
            }
            else
            {
                errors.Add(new SchemaError(path, SchemaErrorKind.UnknownField));
            }
        }
    }

    private static string[] Types(JsonObject schema) => schema["type"] switch
    {
        JsonArray many => [.. many.Select(t => t!.GetValue<string>())],
        JsonValue one => [one.GetValue<string>()],
        _ => [],
    };

    private static string TypeOf(JsonNode? value) => value?.GetValueKind() switch
    {
        null or JsonValueKind.Null => "null",
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        JsonValueKind.String => "string",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        // JSON Schema: 112.0 is an integer too.
        _ => value.AsValue().TryGetValue<decimal>(out var d) && d == decimal.Truncate(d) ? "integer" : "number",
    };
}
