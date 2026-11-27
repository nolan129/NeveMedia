using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace NeveMedia.Infrastructure.Ai.Live;

internal sealed class LiveAudioPipe : IAsyncDisposable
{
    public string Name { get; } = "NeveMedia.Live." + Guid.NewGuid().ToString("N");
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public NamedPipeServerStream Stream { get; }
    public LiveAudioPipe() => Stream = new(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance, 8192, 8192);
    public async Task AuthenticateAsync(CancellationToken ct)
    {
        await Stream.WaitForConnectionAsync(ct);
        // Exact length, no buffered reader that could consume bytes belonging to another protocol.
        byte[] hello = new byte[65];
        await Stream.ReadExactlyAsync(hello, ct);
        if (hello[64] != '\n' || !CryptographicOperations.FixedTimeEquals(hello.AsSpan(0, 64), Encoding.ASCII.GetBytes(Token)))
            throw new AiWorkerException("AuthenticationFailed", "Pipe âm thanh không xác thực được worker.");
    }
    public ValueTask DisposeAsync() => Stream.DisposeAsync();
}
