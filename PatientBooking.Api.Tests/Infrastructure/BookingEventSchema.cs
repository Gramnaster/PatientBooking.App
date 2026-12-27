using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// A validator for the subset of JSON Schema the booking event files use. An unknown keyword fails,
// so a constraint added to a schema cannot be skipped silently.
public static class BookingEventSchema
{
    private static readonly string[] ForbiddenNames =
    [
        "email",
        "firstName",
        "lastName",
        "phone",
        "medicalRecordNumber",
        "dateOfBirth",
        "patientId",
    ];

    public static JsonElement Load(string eventType)
    {
        string path = Path.Combine(SchemaDirectory(), eventType + ".schema.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }

    public static void AssertNoDirectIdentifier(IEnumerable<string> names) =>
        Assert.All(names, name => Assert.DoesNotContain(name, ForbiddenNames, StringComparer.OrdinalIgnoreCase));

    public static void AssertValid(string eventType, JsonElement payload)
    {
        JsonElement schema = Load(eventType);
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(JsonValueKind.Object, payload.ValueKind);

        JsonElement properties = schema.GetProperty("properties");
        string[] names = [.. payload.EnumerateObject().Select(p => p.Name)];

        AssertNoDirectIdentifier(names);
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(
            schema.GetProperty("required").EnumerateArray(),
            required => Assert.Contains(required.GetString()!, names, StringComparer.Ordinal)
        );

        foreach (JsonProperty property in payload.EnumerateObject())
        {
            Assert.True(
                properties.TryGetProperty(property.Name, out JsonElement rule),
                $"{eventType} does not allow the property {property.Name}."
            );
            AssertMatchesRule(property.Name, property.Value, rule);
        }
    }

    private static void AssertMatchesRule(string name, JsonElement value, JsonElement rule)
    {
        foreach (JsonProperty keyword in rule.EnumerateObject())
        {
            bool holds = keyword.Name switch
            {
                "type" => HasType(value, keyword.Value.GetString()),
                "const" => JsonElement.DeepEquals(value, keyword.Value),
                "minimum" => value.ValueKind == JsonValueKind.Number &&
                    value.GetDecimal() >= keyword.Value.GetDecimal(),
                "format" => HasFormat(value, keyword.Value.GetString()),
                "description" => true,
                _ => false,
            };

            Assert.True(holds, $"{name} = {value.GetRawText()} breaks the {keyword.Name} rule.");
        }
    }

    private static bool HasType(JsonElement value, string? type) =>
        type switch
        {
            "string" => value.ValueKind == JsonValueKind.String,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            "number" => value.ValueKind == JsonValueKind.Number,
            _ => false,
        };

    private static bool HasFormat(JsonElement value, string? format) =>
        format switch
        {
            "uuid" => value.TryGetGuid(out _),
            "date-time" => value.TryGetDateTimeOffset(out DateTimeOffset instant) && instant.Offset == TimeSpan.Zero,
            _ => false,
        };

    private static string SchemaDirectory([CallerFilePath] string callerFile = "") =>
        Path.GetFullPath(
            Path.Combine(Path.GetDirectoryName(callerFile)!, "..", "..", "docs", "schemas", "booking-events")
        );
}
