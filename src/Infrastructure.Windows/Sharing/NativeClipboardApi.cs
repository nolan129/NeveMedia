using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Windows.Sharing;

public static class ClipboardFormats
{
    public const string Marker = "NeveMedia.PacketId.v1";
    public const string DropEffect = "Preferred DropEffect";
    public const string Exclude = "ExcludeClipboardContentFromMonitorProcessing";
    public const string History = "CanIncludeInClipboardHistory";
    public const string Cloud = "CanUploadToCloudClipboard";
}

/// <summary>Immediate HGLOBAL data transfers ownership to Windows and survives process exit. No video bytes in memory.</summary>
public sealed class NativeClipboardApi : IClipboardApi, IAsyncDisposable
{
    private readonly StaMessageWindow sta = new(listen: true);
    public long UpdateCount => sta.Updates;
    public uint LastSequence => sta.Sequence;
    public Task<T> OnStaAsync<T>(Func<IClipboardAccess?, T> operation, CancellationToken cancellationToken = default) =>
        sta.InvokeAsync(hwnd =>
        {
            if (!NativeClipboardMethods.OpenClipboard(hwnd)) return operation(null);
            try { return operation(new Access()); }
            finally { NativeClipboardMethods.CloseClipboard(); }
        }, cancellationToken);
    public ValueTask DisposeAsync() => sta.DisposeAsync();

    private sealed class Access : IClipboardAccess
    {
        public ClipboardContents Read()
        {
            var marker = ReadBytes(Register(ClipboardFormats.Marker), 64);
            var paths = ReadFiles();
            return new(paths, marker is { Length: 16 } ? new Guid(marker).ToString("D") : null,
                ReadDword(ClipboardFormats.DropEffect), ReadDword(ClipboardFormats.History), ReadDword(ClipboardFormats.Cloud),
                ReadBytes(Register(ClipboardFormats.Exclude), 64) is not null);
        }
        public void Publish(ClipboardPacket packet)
        {
            var encoded = Encoding.Unicode.GetBytes(packet.FilePaths.Single() + "\0\0");
            if (encoded.Length > 128 * 1024 - 20) throw new InvalidDataException("DROPFILES exceeds bounds.");
            var drop = new byte[20 + encoded.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(drop, 20);
            BinaryPrimitives.WriteUInt32LittleEndian(drop.AsSpan(16), 1);
            encoded.CopyTo(drop, 20);
            PublishFormats(new Dictionary<uint, byte[]>
            {
                [15] = drop,
                [Register(ClipboardFormats.DropEffect)] = BitConverter.GetBytes(1u),
                [Register(ClipboardFormats.Marker)] = Guid.Parse(packet.Marker).ToByteArray(),
                [Register(ClipboardFormats.Exclude)] = [0],
                [Register(ClipboardFormats.History)] = BitConverter.GetBytes(0u),
                [Register(ClipboardFormats.Cloud)] = BitConverter.GetBytes(0u)
            });
        }
        public void WriteText(string text) => PublishFormats(new Dictionary<uint, byte[]> { [13] = Encoding.Unicode.GetBytes(text + "\0") });
        public void Clear()
        {
            if (!NativeClipboardMethods.EmptyClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        private void PublishFormats(Dictionary<uint, byte[]> formats)
        {
            var handles = new Dictionary<uint, nint>();
            try
            {
                // Allocate everything before replacing the user's previous clipboard.
                foreach (var (format, bytes) in formats)
                {
                    var handle = NativeClipboardMethods.GlobalAlloc(0x0042, (nuint)bytes.Length);
                    if (handle == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                    handles.Add(format, handle);
                    var pointer = NativeClipboardMethods.GlobalLock(handle);
                    if (pointer == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                    try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
                    finally { NativeClipboardMethods.GlobalUnlock(handle); }
                }
                Clear();
                foreach (var format in handles.Keys.ToArray())
                {
                    if (NativeClipboardMethods.SetClipboardData(format, handles[format]) == 0)
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    handles[format] = 0; // Windows now owns this allocation, even after the app exits.
                }
            }
            finally { foreach (var handle in handles.Values) if (handle != 0) NativeClipboardMethods.GlobalFree(handle); }
        }

        private static uint Register(string format)
        {
            var id = NativeClipboardMethods.RegisterClipboardFormat(format);
            return id != 0 ? id : throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        private static byte[]? ReadBytes(uint format, int maxBytes)
        {
            var handle = NativeClipboardMethods.GetClipboardData(format);
            if (handle == 0)
            {
                if (NativeClipboardMethods.IsClipboardFormatAvailable(format))
                    throw new InvalidDataException("Clipboard advertises unavailable/delayed data; defer cleanup.");
                return null;
            }
            var size = NativeClipboardMethods.GlobalSize(handle);
            if (size == 0 || size > (nuint)maxBytes) throw new InvalidDataException("Clipboard payload outside size bounds.");
            var pointer = NativeClipboardMethods.GlobalLock(handle);
            if (pointer == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var bytes = new byte[(int)size];
                Marshal.Copy(pointer, bytes, 0, bytes.Length);
                return bytes;
            }
            finally { NativeClipboardMethods.GlobalUnlock(handle); }
        }
        private static uint? ReadDword(string name)
        {
            var bytes = ReadBytes(Register(name), 64);
            return bytes is { Length: >= 4 } ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : null;
        }
        private static string[] ReadFiles()
        {
            var bytes = ReadBytes(15, 128 * 1024);
            if (bytes is null) return [];
            if (bytes.Length < 24) throw new InvalidDataException("Truncated DROPFILES.");
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            if (offset < 20 || offset > bytes.Length - 4 || (offset & 1) != 0 ||
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)) != 1)
                throw new InvalidDataException("Unsupported DROPFILES; ownership cannot be established.");
            var chars = Encoding.Unicode.GetString(bytes, (int)offset, (bytes.Length - (int)offset) & ~1);
            var end = chars.IndexOf("\0\0", StringComparison.Ordinal);
            if (end < 0) throw new InvalidDataException("Unterminated DROPFILES.");
            var paths = chars[..end].Split('\0');
            if (paths.Length > 64 || paths.Any(p => p.Length == 0 || p.Length > 32767 || !Path.IsPathFullyQualified(p)))
                throw new InvalidDataException("Untrusted file list outside bounds.");
            return paths;
        }
    }
}
