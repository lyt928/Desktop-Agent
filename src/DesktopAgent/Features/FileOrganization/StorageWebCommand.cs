using System.Text.Json;

namespace DesktopAgent.Features.FileOrganization;

internal sealed record StorageWebCommand(string Type, string? Id, string? Value, string[]? Ids = null)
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
            string[]? ids = null;
            if (root.TryGetProperty("ids", out var array))
            {
                if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 48) return false;
                var values = new System.Collections.Generic.List<string>();
                foreach (var item in array.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(item.GetString())) return false;
                    values.Add(item.GetString()!);
                }
                ids = values.ToArray();
            }
            command = new(type.GetString()!, Read("id"), Read("value"), ids);
            return true;
        }
        catch (JsonException) { return false; }
    }
}
