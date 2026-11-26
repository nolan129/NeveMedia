using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NeveMedia.Application;

namespace NeveMedia.Infrastructure.Storage;

/// <summary>Register only dedicated application directories, retaining old roots while their artifacts exist.</summary>
public sealed class CacheRoots : ICacheRoots
{
    public IReadOnlyList<string> ManagedRoots { get; }
    public CacheRoots(IEnumerable<string> dedicatedRoots)
    {
        var roots = dedicatedRoots.Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (roots.Length == 0) throw new ArgumentException("At least one dedicated cache root is required.");
        foreach (var root in roots)
        {
            if (string.Equals(root, System.IO.Path.GetPathRoot(root)?.TrimEnd(System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A volume cannot be a managed root.");
            // Creating a root must be an explicit host decision; do not bless an arbitrary directory as cache.
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
            EnsureNoReparsePoints(root);
        }
        ManagedRoots = Array.AsReadOnly(roots);
    }

    public void EnsureManagedPath(string path)
    {
        var full = Normalize(path);
        if (!ManagedRoots.Any(root => IsBelow(full, root))) throw new InvalidOperationException("Path is outside registered managed roots.");
        if (Directory.Exists(full)) throw new InvalidOperationException("Only explicit files may be deleted.");
        EnsureNoReparsePoints(full);
    }

    public void EnsureSaveDestination(string path)
    {
        var full = Normalize(path);
        if (ManagedRoots.Any(root => string.Equals(full, root, StringComparison.OrdinalIgnoreCase) || IsBelow(full, root)))
            throw new InvalidOperationException("A permanent Save destination cannot be inside managed cache.");
        EnsureNoReparsePoints(full);
    }

    internal IDisposable GuardDeletion(string path)
    {
        var handles = new List<SafeFileHandle>();
        try
        {
            EnsureManagedPath(path);
            if (OperatingSystem.IsWindows())
            {
                // Pin EVERY ancestor, including the cache root and its parents. Omitting FileShare.Delete
                // prevents a junction/rename swap between validation and File.Delete.
                var ancestors = new Stack<string>();
                for (var d = new DirectoryInfo(System.IO.Path.GetDirectoryName(Normalize(path))!); d is not null; d = d.Parent)
                    ancestors.Push(d.FullName);
                foreach (var directory in ancestors)
                {
                    if (!Directory.Exists(directory)) break; // An absent parent means there is no file to delete.
                    var handle = CreateFile(directory, 0, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                    if (handle.IsInvalid)
                    {
                        var error = Marshal.GetLastWin32Error();
                        handle.Dispose();
                        throw new IOException("Cannot pin cleanup directory: " + directory, new Win32Exception(error));
                    }
                    handles.Add(handle);
                    EnsureNoReparsePoints(directory);
                }
            }
            EnsureManagedPath(path);
            return new DirectoryGuard(handles);
        }
        catch
        {
            foreach (var handle in handles) handle.Dispose();
            throw;
        }
    }

    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!System.IO.Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new ArgumentException("An ordinary absolute filesystem path is required.", nameof(path));
        // GetFullPath itself removes Windows trailing dots/spaces, so reject aliases BEFORE normalizing.
        if (OperatingSystem.IsWindows() && path.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
            .Any(segment => segment is not ("." or "..") && (segment.EndsWith(' ') || segment.EndsWith('.'))))
            throw new ArgumentException("Ambiguous Windows path segments are not allowed.");
        var full = System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows() && full.AsSpan(2).Contains(':')) throw new ArgumentException("Alternate data streams are not managed files.");
        return full;
    }

    private static bool IsBelow(string path, string root) => path.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static void EnsureNoReparsePoints(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = System.IO.Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Reparse points are not allowed in managed file paths.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private sealed class DirectoryGuard(List<SafeFileHandle> handles) : IDisposable
    {
        public void Dispose() { foreach (var handle in handles) handle.Dispose(); }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
}

public sealed class ArtifactFileSystem(CacheRoots roots) : IArtifactFileSystem
{
    // Attribute reads distinguish absence from access failures; File.Exists would silently mask access errors.
    public bool Exists(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.Directory) == 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
    public long Length(string path) => new FileInfo(path).Length;
    public void Delete(string path)
    {
        using var guard = roots.GuardDeletion(path);
        File.Delete(path);
    }
}
