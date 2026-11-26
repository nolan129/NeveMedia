using System.IO;

namespace NeveMedia.PoC3;

public sealed record ClipboardPacket(Guid Id, string FilePath)
{
    public static ClipboardPacket Create(string path, Guid? id = null)
    {
        var fullPath = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(fullPath), ".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Exactly one existing MP4 is required.", nameof(path));
        if (!File.Exists(fullPath)) throw new FileNotFoundException("MP4 does not exist.", fullPath);
        return new ClipboardPacket(id ?? Guid.NewGuid(), fullPath);
    }
}

public sealed record PublishResult(string Status, int Attempts, double ElapsedMs, int HResult);
public sealed record RevokeResult(string Status, int OpenAttempts, int Win32Error);
public sealed record ListenerStatus(long Updates, uint Sequence, string Apartment);

public static class ClipboardFormats
{
    public const string Marker = "NeveMedia.PoC3.PacketId.v1";
    public const string DropEffect = "Preferred DropEffect";
    public const string Exclude = "ExcludeClipboardContentFromMonitorProcessing";
    public const string History = "CanIncludeInClipboardHistory";
    public const string Cloud = "CanUploadToCloudClipboard";
}
