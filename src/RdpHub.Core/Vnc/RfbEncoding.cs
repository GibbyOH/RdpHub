namespace RdpHub.Core.Vnc;

/// <summary>Rectangle encodings and pseudo-encodings RDP Hub understands (RFC 6143 §7.7, §7.8).</summary>
public static class RfbEncoding
{
    public const int Raw = 0;
    public const int CopyRect = 1;
    public const int Zrle = 16;

    /// <summary>The server sends the pointer's shape instead of drawing it into the screen, so it moves without lag.</summary>
    public const int Cursor = -239;

    /// <summary>The server's screen changed size.</summary>
    public const int DesktopSize = -223;

    /// <summary>No more rectangles in this update, whatever the count said.</summary>
    public const int LastRect = -224;

    /// <summary>
    /// What RDP Hub asks for, best first: ZRLE (compressed), CopyRect, Raw, then the pseudo-encodings. A server uses only
    /// those it supports; Raw always works.
    /// </summary>
    public static IReadOnlyList<int> Preferred { get; } = new[] { Zrle, CopyRect, Raw, Cursor, DesktopSize, LastRect };

    /// <summary>Uncompressed only: no compression work for the server, at the cost of more data (for fast local networks).</summary>
    public static IReadOnlyList<int> Uncompressed { get; } = new[] { CopyRect, Raw, Cursor, DesktopSize, LastRect };
}
