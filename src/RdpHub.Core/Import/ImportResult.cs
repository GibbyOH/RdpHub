using RdpHub.Core.Models;

namespace RdpHub.Core.Import;

/// <summary>Groups and connections read from another app, plus files that could not be read.</summary>
public sealed record ImportResult(
    IReadOnlyList<Group> Groups,
    IReadOnlyList<Connection> Connections,
    IReadOnlyList<string> Warnings)
{
    public static ImportResult Empty { get; } = new(Array.Empty<Group>(), Array.Empty<Connection>(), Array.Empty<string>());
}

/// <summary>Default data locations of the two Microsoft Remote Desktop clients.</summary>
public static class KnownLocations
{
    private static string Packages =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");

    /// <summary>Windows App (package MicrosoftCorporationII.Windows365).</summary>
    public static string WindowsAppPackage => Path.Combine(Packages, "MicrosoftCorporationII.Windows365_8wekyb3d8bbwe");

    /// <summary>The older "Remote Desktop" Store app, which supported groups.</summary>
    public static string LegacyRemoteDesktopData =>
        Path.Combine(Packages, "Microsoft.RemoteDesktop_8wekyb3d8bbwe", "LocalState", "RemoteDesktopData");
}
