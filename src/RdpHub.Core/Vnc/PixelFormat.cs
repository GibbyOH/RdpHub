using System.Buffers.Binary;

namespace RdpHub.Core.Vnc;

/// <summary>An RFB pixel format (RFC 6143 §7.4). RDP Hub always asks for <see cref="Bgrx32"/>.</summary>
public sealed record PixelFormat(
    byte BitsPerPixel, byte Depth, bool BigEndian, bool TrueColor,
    ushort RedMax, ushort GreenMax, ushort BlueMax, byte RedShift, byte GreenShift, byte BlueShift)
{
    /// <summary>32 bits a pixel, little-endian, red in bits 16–23: bytes B, G, R, unused, the same as a Windows 32-bit bitmap.</summary>
    public static PixelFormat Bgrx32 { get; } = new(32, 24, false, true, 255, 255, 255, 16, 8, 0);

    public const int Size = 16;

    public static PixelFormat Read(ReadOnlySpan<byte> data) => new(
        data[0], data[1], data[2] != 0, data[3] != 0,
        BinaryPrimitives.ReadUInt16BigEndian(data[4..]), BinaryPrimitives.ReadUInt16BigEndian(data[6..]),
        BinaryPrimitives.ReadUInt16BigEndian(data[8..]), data[10], data[11], data[12]);

    public void Write(Span<byte> destination)
    {
        destination[..Size].Clear();
        destination[0] = BitsPerPixel;
        destination[1] = Depth;
        destination[2] = (byte)(BigEndian ? 1 : 0);
        destination[3] = (byte)(TrueColor ? 1 : 0);
        BinaryPrimitives.WriteUInt16BigEndian(destination[4..], RedMax);
        BinaryPrimitives.WriteUInt16BigEndian(destination[6..], GreenMax);
        BinaryPrimitives.WriteUInt16BigEndian(destination[8..], BlueMax);
        destination[10] = RedShift;
        destination[11] = GreenShift;
        destination[12] = BlueShift;
    }
}
