using System.Text.Json;
using System.Text.Json.Serialization;

namespace RdpHub.Core.Storage;

/// <summary>The JSON shape RDP Hub writes everywhere: indented, camelCase, enums as names (library.json, settings, backups).</summary>
internal static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
