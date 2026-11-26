using System.Buffers.Binary;
using System.Text;
using NeveMedia.Application;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Tests;

public class FragmentProbeTests
{
    internal static byte[] Box(string type, params byte[][] payload)
    {
        var body = payload.SelectMany(p => p).ToArray();
        var bytes = new byte[body.Length + 8];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)bytes.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4); body.CopyTo(bytes, 8);
        return bytes;
    }
    internal static byte[] Fragment(bool moov = true, bool media = true) =>
        Box("ftyp", Encoding.ASCII.GetBytes("isom0000"))
        .Concat(moov ? Box("moov", Box("trak"), Box("mvex")) : [])
        .Concat(Box("moof", Box("traf", Box("tfhd", new byte[8]), Box("trun", new byte[8]))))
        .Concat(media ? Box("mdat", new byte[] { 1, 2, 3, 4 }) : []).ToArray();

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Complete_fragment_with_or_without_truncated_tail_is_recoverable(bool tail)
    {
        using var f = new StorageFixture(); var path = Path.Combine(f.Root, "fragment.partial");
        await File.WriteAllBytesAsync(path, tail ? Fragment().Concat(new byte[] { 0, 0, 1 }).ToArray() : Fragment());
        Assert.Equal(FragmentValidity.Valid, await new FragmentedMp4Probe().InspectAsync(path));
    }
    [Theory]
    [InlineData(false, true)] [InlineData(true, false)]
    public async Task Inconclusive_mp4_is_preserved_for_stronger_probe(bool moov, bool media)
    {
        using var f = new StorageFixture(); var path = Path.Combine(f.Root, "inconclusive.partial");
        await File.WriteAllBytesAsync(path, Fragment(moov, media));
        Assert.Equal(FragmentValidity.Unknown, await new FragmentedMp4Probe().InspectAsync(path));
    }
    [Fact]
    public async Task Nonfragmented_mp4_is_not_declared_disposable()
    {
        using var f = new StorageFixture(); var path = Path.Combine(f.Root, "ordinary.partial");
        await File.WriteAllBytesAsync(path, Box("ftyp", new byte[8]).Concat(Box("moov", Box("trak"))).Concat(Box("mdat", new byte[100])).ToArray());
        Assert.Equal(FragmentValidity.Unknown, await new FragmentedMp4Probe().InspectAsync(path));
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(7)]
    public async Task Empty_or_truncated_nonmedia_is_invalid(int length)
    {
        using var f = new StorageFixture(); var path = Path.Combine(f.Root, "empty.partial");
        await File.WriteAllBytesAsync(path, new byte[length]);
        Assert.Equal(FragmentValidity.Invalid, await new FragmentedMp4Probe().InspectAsync(path));
    }
    [Fact]
    public async Task Oversized_box_length_does_not_allocate_or_overflow()
    {
        using var f = new StorageFixture(); var path = Path.Combine(f.Root, "bad.partial"); var bytes = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 1); Encoding.ASCII.GetBytes("moov").CopyTo(bytes, 4);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(8), ulong.MaxValue); await File.WriteAllBytesAsync(path, bytes);
        Assert.Equal(FragmentValidity.Invalid, await new FragmentedMp4Probe().InspectAsync(path));
    }
    [Fact]
    public async Task Real_structure_probe_drives_recovery_to_new_unverified_artifact()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(ArtifactState.Writing, path: Path.Combine(f.Root, "source.partial"));
        await File.WriteAllBytesAsync(a.Path, Fragment());
        var recovery = new RecoveryService(f.Store, f.Clock, f.Roots, f.Manifests, f.Processes, new FragmentedMp4Probe(), f.Files, f.Cleanup);
        Assert.Equal(1, (await recovery.RunAsync()).RecoveredArtifacts);
        var recovered = await f.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts().Single(x => x.ParentId == a.Id)));
        Assert.Equal(ArtifactState.Recoverable, recovered.State); Assert.Equal(IntegrityStatus.Unknown, recovered.IntegrityStatus);
        Assert.NotEqual(a.Path, recovered.Path); Assert.Throws<InvalidOperationException>(recovered.EnsureReady);
    }
}
