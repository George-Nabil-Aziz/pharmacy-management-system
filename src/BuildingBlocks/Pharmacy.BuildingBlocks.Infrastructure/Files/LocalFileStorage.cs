using System.Security.Cryptography;

namespace Pharmacy.BuildingBlocks.Infrastructure.Files;

/// <summary>Storage for uploaded files (ADR-006). The first release uses a private server folder (D-06).</summary>
public interface IFileStorage
{
    /// <summary>The content is on the disk when this returns, so the caller may commit the row that names it.</summary>
    Task<Guid> SaveAsync(Stream content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Like <see cref="SaveAsync(Stream, CancellationToken)"/> for a file that is written piece by piece under an id the caller has
    /// recorded before, so that a file that was cut off can be found and deleted. Returns the size in bytes.
    /// </summary>
    Task<long> SaveAsync(Guid id, Func<Stream, Task> write, CancellationToken cancellationToken = default);

    /// <summary>Opens a stored file. Throws <see cref="FileNotFoundException"/> when it does not exist.</summary>
    Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Throws when files cannot be stored at the moment.</summary>
    Task CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Stores files under <c>root/{first two hex chars}/{id}</c>. The file name is the generated id only; user-supplied
/// names never reach the disk, so path traversal is impossible. Files are served exclusively through authorized API
/// endpoints, never as static content.
/// </summary>
public sealed class LocalFileStorage : IFileStorage
{
    private readonly string _root;

    public LocalFileStorage(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _root = Path.GetFullPath(rootPath);
        Directory.CreateDirectory(_root);
    }

    public async Task<Guid> SaveAsync(Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var id = Guid.CreateVersion7();
        var path = PathOf(id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await content.CopyToAsync(file, cancellationToken);
        file.Flush(flushToDisk: true); // otherwise a power failure could lose the file after the database has committed
        return id;
    }

    public async Task<long> SaveAsync(Guid id, Func<Stream, Task> write, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(write);
        var path = PathOf(id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await write(file);
        await file.FlushAsync(cancellationToken);
        file.Flush(flushToDisk: true);
        return file.Length;
    }

    public Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var path = PathOf(id);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The file does not exist.", id.ToString("N"));
        }

        return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var path = PathOf(id);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Writes a file, because a folder that can be read may still be full or write-protected. It removes itself. NTFS keeps a file of a few
    /// bytes in its own table, which works on a full disk too, and a compressed folder makes zeros small: so 64 KB of random bytes.
    /// </summary>
    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        await using var file = new FileStream(Path.Combine(_root, $"check-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        await file.WriteAsync(RandomNumberGenerator.GetBytes(64 * 1024), cancellationToken);
        file.Flush(flushToDisk: true);
    }

    private string PathOf(Guid id)
    {
        var name = id.ToString("N");
        var path = Path.GetFullPath(Path.Combine(_root, name[..2], name));
        return path.StartsWith(_root, StringComparison.Ordinal) ? path : throw new InvalidOperationException("Invalid file path.");
    }
}
