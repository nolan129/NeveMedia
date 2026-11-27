using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

internal static class ClipboardTestAccess
{
    internal static async Task<ClipboardContents> ReadAsync(IClipboardApi api,
        Func<TimeSpan, CancellationToken, Task>? delay = null, CancellationToken cancellationToken = default)
    {
        delay ??= Task.Delay;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // A null access is OpenClipboard contention, not missing clipboard contents.
            // Retry only acquisition: malformed or unexpected data must still fail immediately.
            var contents = await api.OnStaAsync(access => access?.Read(), cancellationToken);
            if (contents is not null) return contents;
            if (attempt < 5) await delay(TimeSpan.FromMilliseconds(25 << attempt), cancellationToken);
        }
        throw new IOException("OpenClipboard remained busy after 6 read attempts.");
    }
}
