using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NeveMedia.PoC3;

public sealed record ClipboardSnapshot(uint Sequence, string[] Formats, string[] Files,
    string? PacketId, uint? DropEffect, uint? History, uint? Cloud, bool Excluded);

public static class ClipboardInspector
{
    // No OLE deserialization: read only small, explicitly bounded HGLOBAL payloads.
    public static ClipboardSnapshot Read()
    {
        // A non-null HWND provides an unambiguous lock identity, even in console readers.
        var window = NativeMethods.CreateWindowEx(0, "STATIC", "PoC3 reader", 0, 0, 0, 1, 1, new nint(-3), 0, 0, 0);
        if (window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (!NativeMethods.OpenClipboard(window)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return ReadLocked(); }
            finally { NativeMethods.CloseClipboard(); }
        }
        finally { NativeMethods.DestroyWindow(window); }
    }

    public static async Task<ClipboardSnapshot> ReadAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return Read(); }
            catch (Win32Exception error) when (attempt < 5 && error.NativeErrorCode is 5 or 170)
            {
                await Task.Delay(50 << (attempt - 1));
            }
        }
    }

    internal static uint Register(string name)
    {
        var format = NativeMethods.RegisterClipboardFormat(name);
        if (format == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return format;
    }

    internal static ClipboardSnapshot ReadLocked()
    {
        var formats = new List<string>();
        uint previous = 0;
        while (true)
        {
            Marshal.SetLastPInvokeError(0);
            var next = NativeMethods.EnumClipboardFormats(previous);
            if (next == 0)
            {
                var error = Marshal.GetLastWin32Error();
                if (error != 0) throw new Win32Exception(error);
                break;
            }
            if (formats.Count >= 128) throw new InvalidDataException("Too many clipboard formats.");
            var name = new StringBuilder(256);
            formats.Add(next == NativeMethods.FileDrop ? "CF_HDROP" :
                NativeMethods.GetClipboardFormatName(next, name, name.Capacity) > 0 ? name.ToString() : $"CF_{next}");
            previous = next;
        }
        var marker = ReadBytes(Register(ClipboardFormats.Marker), 64);
        return new ClipboardSnapshot(NativeMethods.GetClipboardSequenceNumber(), formats.ToArray(), ReadFilesLocked(),
            marker is { Length: 16 } ? new Guid(marker).ToString("D") : null,
            ReadDword(ClipboardFormats.DropEffect), ReadDword(ClipboardFormats.History), ReadDword(ClipboardFormats.Cloud),
            formats.Contains(ClipboardFormats.Exclude));
    }

    internal static bool MatchesLocked(ClipboardPacket packet)
    {
        var marker = ReadBytes(Register(ClipboardFormats.Marker), 64);
        if (marker is not { Length: 16 } || new Guid(marker) != packet.Id) return false;
        var files = ReadFilesLocked();
        return files.Length == 1 && string.Equals(files[0], packet.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    private static uint? ReadDword(string name)
    {
        var bytes = ReadBytes(Register(name), 64);
        return bytes is { Length: >= 4 } ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : null;
    }

    private static byte[]? ReadBytes(uint format, int maxBytes)
    {
        var handle = NativeMethods.GetClipboardData(format);
        if (handle == 0) return null;
        var size = NativeMethods.GlobalSize(handle);
        if (size == 0 || size > (nuint)maxBytes) throw new InvalidDataException("Clipboard payload outside size limit.");
        var pointer = NativeMethods.GlobalLock(handle);
        if (pointer == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var bytes = new byte[(int)size];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { NativeMethods.GlobalUnlock(handle); }
    }

    private static string[] ReadFilesLocked()
    {
        var bytes = ReadBytes(NativeMethods.FileDrop, 128 * 1024);
        if (bytes == null) return [];
        if (bytes.Length < 24) throw new InvalidDataException("Truncated DROPFILES.");
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (offset < 20 || offset > bytes.Length - 4 || (offset & 1) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)) != 1)
            throw new InvalidDataException("Unsupported DROPFILES; refuse ownership.");
        var chars = Encoding.Unicode.GetString(bytes, (int)offset, (bytes.Length - (int)offset) & ~1);
        var end = chars.IndexOf("\0\0", StringComparison.Ordinal);
        if (end < 0) throw new InvalidDataException("Unterminated DROPFILES.");
        var paths = chars[..end].Split('\0');
        if (paths.Length > 64 || paths.Any(p => p.Length == 0 || p.Length > 32767))
            throw new InvalidDataException("File list outside limits.");
        return paths;
    }
}
