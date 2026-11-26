using System.Security.Cryptography;
using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Windows.Sharing;

/// <summary>Byte-identical save of an already verified MP4; never remuxes or modifies the source.</summary>
public sealed class StreamingSaveFileOperations(ICacheRoots roots) : ISaveFileOperations
{
    public async Task<IStagedSave> StageAsync(MediaArtifact source, string destination,
        CancellationToken cancellationToken = default)
    {
        roots.EnsureSaveDestination(destination);
        var directory = Path.GetDirectoryName(destination) ?? throw new ArgumentException("Missing destination directory.");
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        var partial = Path.Combine(directory, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.partial");
        var staged = new StagedSave(roots, partial, destination);
        try
        {
            // Deny writes/delete while copying and comparing hashes; bounded buffers, never a video byte array.
            await using (var input = new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (input.Length != source.Bytes || source.Bytes <= 0) throw new InvalidDataException("Source metadata mismatch.");
                await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    staged.OwnsPartial = true;
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                    await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                    if (output.Length != source.Bytes) throw new InvalidDataException("Incomplete Save output.");
                    input.Position = 0;
                    output.Position = 0;
                    var sourceHash = await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false);
                    var savedHash = await SHA256.HashDataAsync(output, cancellationToken).ConfigureAwait(false);
                    if (!CryptographicOperations.FixedTimeEquals(sourceHash, savedHash))
                        throw new InvalidDataException("Save verification failed.");
                }
            }
            return staged;
        }
        catch { staged.Dispose(); throw; }
    }

    private sealed class StagedSave(ICacheRoots roots, string partial, string destination) : IStagedSave
    {
        public bool OwnsPartial { get; set; }
        private bool committed;
        public void Commit(bool overwriteConfirmed)
        {
            ObjectDisposedException.ThrowIf(!OwnsPartial, this);
            roots.EnsureSaveDestination(destination);
            roots.EnsureSaveDestination(partial);
            File.Move(partial, destination, overwriteConfirmed);
            committed = true;
            OwnsPartial = false;
        }
        public void Dispose()
        {
            if (!OwnsPartial || committed) return;
            // Only our unique, explicitly-created staging file; never source/destination/user files.
            roots.EnsureSaveDestination(partial);
            File.Delete(partial);
            OwnsPartial = false;
        }
    }
}
