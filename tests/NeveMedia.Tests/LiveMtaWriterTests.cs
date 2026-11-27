using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai.Live;

namespace NeveMedia.Tests;

public class LiveMtaWriterTests
{
    [Fact]
    public async Task Header_matches_every_byte_and_sequence_starts_at_zero()
    {
        using var stream = new MemoryStream(); var writer = new MtaWriter(stream);
        await writer.WriteAsync(new(0x0102030405060708, new byte[] { 0x11, 0x22, 0x33, 0x44 }));
        byte[] expected = [0x4d,0x54,0x41,0x31, 1,0,48,0, 0,0,0,0,0,0,0,0,
            1,0,0,0, 1,0,0,0, 8,7,6,5,4,3,2,1, 0x80,0x3e,0,0, 1,0,1,0, 2,0,0,0, 4,0,0,0, 0x11,0x22,0x33,0x44];
        Assert.Equal(expected, stream.ToArray());
        await writer.WriteAsync(new(10, new byte[2]));
        Assert.Equal(1, stream.ToArray()[52 + 8]);
        Assert.All(stream.ToArray().Skip(52 + 9).Take(7), b => Assert.Equal(0, b));
    }
    [Theory] [InlineData(-1, 2)] [InlineData(0, 0)] [InlineData(0, 3)] [InlineData(0, 32002)]
    public async Task Invalid_blocks_are_rejected_before_writing(long start, int bytes)
    {
        using var stream = new MemoryStream(); var writer = new MtaWriter(stream);
        await Assert.ThrowsAsync<ArgumentException>(() => writer.WriteAsync(new(start, new byte[bytes])));
        Assert.Equal(0, stream.Length);
    }
    [Fact] public async Task One_second_is_the_maximum_legal_payload()
    { using var s = new MemoryStream(); await new MtaWriter(s).WriteAsync(new(0, new byte[32000])); Assert.Equal(32048, s.Length); }
}
