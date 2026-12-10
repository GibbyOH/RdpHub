using System.Buffers.Binary;
using System.Text;

namespace RdpHub.Core.Vnc;

/// <summary>Client-to-server messages (RFC 6143 §7.5), as the bytes to send.</summary>
public static class RfbMessages
{
    public static byte[] SetPixelFormat(PixelFormat format)
    {
        var message = new byte[4 + PixelFormat.Size];
        message[0] = 0;
        format.Write(message.AsSpan(4));
        return message;
    }

    public static byte[] SetEncodings(IReadOnlyList<int> encodings)
    {
        var message = new byte[4 + 4 * encodings.Count];
        message[0] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)encodings.Count);
        for (var i = 0; i < encodings.Count; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(4 + 4 * i), encodings[i]);
        }
        return message;
    }

    public static byte[] FramebufferUpdateRequest(bool incremental, int x, int y, int width, int height)
    {
        var message = new byte[10];
        message[0] = 3;
        message[1] = (byte)(incremental ? 1 : 0);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), (ushort)y);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(6), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(8), (ushort)height);
        return message;
    }

    public static byte[] KeyEvent(uint keySym, bool down)
    {
        var message = new byte[8];
        message[0] = 4;
        message[1] = (byte)(down ? 1 : 0);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), keySym);
        return message;
    }

    /// <param name="buttons">Bit 0 left, 1 middle, 2 right, 3/4 wheel up/down, 5/6 wheel left/right.</param>
    public static byte[] PointerEvent(int x, int y, byte buttons)
    {
        var message = new byte[6];
        message[0] = 5;
        message[1] = buttons;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)Math.Clamp(x, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), (ushort)Math.Clamp(y, 0, ushort.MaxValue));
        return message;
    }

    /// <summary>The clipboard, as Latin-1 (the only text RFB defines); characters outside it become "?".</summary>
    public static byte[] ClientCutText(string text)
    {
        var bytes = Encoding.Latin1.GetBytes(text.Replace("\r\n", "\n"));
        var message = new byte[8 + bytes.Length];
        message[0] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), (uint)bytes.Length);
        bytes.CopyTo(message, 8);
        return message;
    }
}
