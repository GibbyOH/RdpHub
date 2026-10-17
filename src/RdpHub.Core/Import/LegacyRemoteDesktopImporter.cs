using System.Xml;
using System.Xml.Linq;
using RdpHub.Core.Models;

namespace RdpHub.Core.Import;

/// <summary>
/// Reads groups and saved PCs from the old Remote Desktop Store app. It stores each item as a
/// DataContract XML file: groups\{id}.model and LocalWorkspace\connections\{id}.model.
/// Saved credentials are deliberately not read.
/// </summary>
public static class LegacyRemoteDesktopImporter
{
    private static readonly XNamespace Models = "http://schemas.datacontract.org/2004/07/RdClient.Shared.Models";

    public static ImportResult Import(string dataDirectory)
    {
        if (!Directory.Exists(dataDirectory))
        {
            return ImportResult.Empty;
        }

        var warnings = new List<string>();
        var groups = ReadAll(Path.Combine(dataDirectory, "groups"), warnings, ParseGroup);
        var connections = ReadAll(Path.Combine(dataDirectory, "LocalWorkspace", "connections"), warnings, ParseConnection);

        // Drop group references that point at groups that no longer exist.
        var groupIds = groups.Select(g => g.Id).ToHashSet();
        var cleaned = connections
            .Select(c => c.GroupId is { } id && !groupIds.Contains(id) ? c with { GroupId = null } : c)
            .ToArray();

        return new ImportResult(groups, cleaned, warnings);
    }

    public static Group? ParseGroup(Guid id, XDocument document)
    {
        var root = document.Root;
        var name = root?.Element(Models + "Name")?.Value;
        return root is null || !IsModelType(root, "GroupModel") || string.IsNullOrWhiteSpace(name)
            ? null
            : new Group(id, name.Trim());
    }

    public static Connection? ParseConnection(Guid id, XDocument document, DateTimeOffset modified)
    {
        var root = document.Root;
        var host = root?.Element(Models + "HostName")?.Value?.Trim();
        if (root is null || !IsModelType(root, "DesktopModel") || string.IsNullOrEmpty(host))
        {
            return null;
        }

        var (hostName, port) = HostParsing.SplitHostPort(host);
        Guid? groupId = Guid.TryParse(root.Element(Models + "GroupId")?.Value, out var g) && g != Guid.Empty ? g : null;
        return new Connection
        {
            Id = id,
            DisplayName = root.Element(Models + "FriendlyName")?.Value?.Trim() ?? "",
            Host = hostName,
            Port = port,
            GroupId = groupId,
            Source = ConnectionSource.LegacyRemoteDesktop,
            AddedAt = modified,
        };
    }

    private static bool IsModelType(XElement root, string typeName)
    {
        var type = root.Attribute(XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance"))?.Value ?? "";
        return type.EndsWith(":" + typeName, StringComparison.Ordinal) || type == typeName;
    }

    private static List<T> ReadAll<T>(string directory, List<string> warnings, Func<Guid, XDocument, DateTimeOffset, T?> parse)
        where T : class
    {
        var items = new List<T>();
        if (!Directory.Exists(directory))
        {
            return items;
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.model"))
        {
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var id))
            {
                continue;
            }
            try
            {
                var item = parse(id, XDocument.Load(file), File.GetLastWriteTimeUtc(file));
                if (item is not null)
                {
                    items.Add(item);
                }
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Skipped {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        return items;
    }

    private static List<Group> ReadAll(string directory, List<string> warnings, Func<Guid, XDocument, Group?> parse) =>
        ReadAll<Group>(directory, warnings, (id, doc, _) => parse(id, doc));
}
