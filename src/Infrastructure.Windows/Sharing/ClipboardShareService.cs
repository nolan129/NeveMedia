using System.Diagnostics;
using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Windows.Sharing;

public sealed record ClipboardContents(IReadOnlyList<string> Paths, string? Marker,
    uint? PreferredDropEffect = null, uint? History = null, uint? Cloud = null, bool Exclude = false);
public interface IClipboardAccess
{
    ClipboardContents Read();
    void Publish(ClipboardPacket packet);
    void WriteText(string text);
    void Clear();
}
/// <summary>The callback runs on STA, under one OpenClipboard; null means contention.</summary>
public interface IClipboardApi
{
    Task<T> OnStaAsync<T>(Func<IClipboardAccess?, T> operation, CancellationToken cancellationToken = default);
}

public sealed class ClipboardShareService(IClipboardApi api) : IFileClipboard
{
    public async Task<ClipboardPublishResult> PublishAsync(ClipboardPacket packet, CancellationToken cancellationToken = default)
    {
        if (packet.FilePaths.Count != 1 || !Guid.TryParse(packet.Marker, out _) ||
            !Path.IsPathFullyQualified(packet.FilePaths[0]) ||
            !(string.Equals(Path.GetExtension(packet.FilePaths[0]), ".mp4", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(Path.GetExtension(packet.FilePaths[0]), ".gif", StringComparison.OrdinalIgnoreCase)) ||
            !File.Exists(packet.FilePaths[0]))
            throw new ArgumentException("Exactly one existing, absolute MP4/GIF and a GUID marker are required.", nameof(packet));
        var stopwatch = Stopwatch.StartNew();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await api.OnStaAsync(access =>
            {
                if (access is null) return ClipboardPublishStatus.Busy;
                try { access.Publish(packet); return ClipboardPublishStatus.Published; }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
                { return ClipboardPublishStatus.Uncertain; }
            }, cancellationToken).ConfigureAwait(false);
            if (result != ClipboardPublishStatus.Busy || attempt == 5)
                return new(result, attempt);
            var delay = (50 << (attempt - 1)) + Random.Shared.Next(0, 16);
            if (stopwatch.ElapsedMilliseconds + delay >= 1500) return new(result, attempt);
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException("Unreachable retry state.");
    }

    public async Task CopyTextAsync(string text, CancellationToken cancellationToken = default)
    {
        if (text.Length > 32767 || text.Contains('\0')) throw new ArgumentException("Text outside clipboard limits.", nameof(text));
        var stopwatch = Stopwatch.StartNew();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var success = await api.OnStaAsync(access =>
            {
                if (access is null) return false;
                access.WriteText(text);
                return true;
            }, cancellationToken).ConfigureAwait(false);
            if (success) return;
            var delay = (50 << (attempt - 1)) + Random.Shared.Next(0, 16);
            if (attempt == 5 || stopwatch.ElapsedMilliseconds + delay >= 1500) break;
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        throw new IOException("Clipboard đang bận. Hãy thử lại.");
    }

    public Task<ClipboardObservation> InspectAsync(CancellationToken cancellationToken = default) =>
        api.OnStaAsync(access =>
        {
            if (access is null) return new ClipboardObservation(true, [], null);
            try { var value = access.Read(); return new ClipboardObservation(false, value.Paths, value.Marker); }
            catch (Exception ex) when (ex is InvalidDataException or System.ComponentModel.Win32Exception)
            { return new ClipboardObservation(true, [], null); }
        }, cancellationToken);
}

public sealed class ClipboardState(IClipboardApi api) : IClipboardState
{
    public Task<ClipboardCleanupResult> PrepareForDeletionAsync(IReadOnlyList<string> paths,
        IReadOnlyList<ClipboardPacket> expectedPackets, CancellationToken cancellationToken = default) =>
        api.OnStaAsync(access =>
        {
            if (access is null) return ClipboardCleanupResult.Busy;
            try
            {
                var content = access.Read();
                var normalized = content.Paths.Select(NormalizeReference).ToArray();
                var candidates = paths.Select(NormalizeReference).ToArray();
                if (!normalized.Intersect(candidates, StringComparer.OrdinalIgnoreCase).Any())
                    return ClipboardCleanupResult.Unreferenced;
                var own = content.Paths.Count == 1 && expectedPackets.Any(packet =>
                    packet.State == ClipboardPacketState.Published && packet.Marker == content.Marker &&
                    packet.FilePaths.Count == 1 && string.Equals(packet.FilePaths[0], content.Paths[0], StringComparison.OrdinalIgnoreCase));
                if (!own) return ClipboardCleanupResult.ForeignReference;
                // Read + verify + clear are in this same locked callback. Never clear from an update event.
                access.Clear();
                return ClipboardCleanupResult.AppPacketRevoked;
            }
            catch (Exception ex) when (ex is InvalidDataException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
            { return ClipboardCleanupResult.Busy; }
        }, cancellationToken);

    private static string NormalizeReference(string path)
    {
        // Ordinary aliases (slashes, dot segments) must not hide a reference from cleanup.
        // Unsupported/short/reparse aliases cannot establish absence, so conservatively defer.
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.Contains('~'))
            throw new InvalidDataException("Ambiguous clipboard reference.");
        var full = Path.GetFullPath(path);
        for (var current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Clipboard reference traverses a reparse point.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return full;
    }
}
