using System.Text.Json;

namespace DesktopAgent.Features.FileOrganization;

internal sealed record StorageWebCommand(string Type, string? Id, string? Value)
{
    internal static bool TryParse(string json, out StorageWebCommand? command)
    {
        command = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(type.GetString())) return false;
            string? Read(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            command = new(type.GetString()!, Read("id"), Read("value"));
            return true;
        }
        catch (JsonException) { return false; }
    }
}
