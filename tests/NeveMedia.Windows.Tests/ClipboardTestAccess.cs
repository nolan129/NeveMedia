using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

internal static class ClipboardTestAccess
{
    internal static Task<ClipboardContents> ReadAsync(IClipboardApi api,
        Func<TimeSpan, CancellationToken, Task>? delay = null, CancellationToken cancellationToken = default) =>
        api.OnStaAsync(access => access!.Read(), cancellationToken);
}
