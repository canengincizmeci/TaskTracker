using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using TaskTracker.Bussiness.Abstract;

namespace TaskTracker.API.Services;

public sealed class PrivatePersonalDataExportStore(
    IOptions<PersonalDataExportOptions> options,
    IWebHostEnvironment environment,
    ILogger<PrivatePersonalDataExportStore>? logger = null) : IPersonalDataExportStore
{
    private readonly string _root = Path.GetFullPath(
        Path.IsPathRooted(options.Value.RootPath)
            ? options.Value.RootPath
            : Path.Combine(environment.ContentRootPath, options.Value.RootPath));

    public async Task<SavedExportArchive> SaveAsync(
        Func<Stream, CancellationToken, Task> writeArchive,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_root);
        var key = Guid.NewGuid().ToString("N");
        var finalPath = Resolve(key);
        var temporaryPath = finalPath + ".tmp";
        var created = false;
        try
        {
            long sizeBytes;
            string sha256Hex;
            await using (var destination = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                await writeArchive(destination, cancellationToken);
                await destination.FlushAsync(cancellationToken);
                sizeBytes = destination.Length;
            }

            cancellationToken.ThrowIfCancellationRequested();

            await using (var readBack = new FileStream(
                temporaryPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var hashBytes = await SHA256.HashDataAsync(readBack, cancellationToken);
                sha256Hex = Convert.ToHexStringLower(hashBytes);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, finalPath);
            return new SavedExportArchive(key, sizeBytes, sha256Hex);
        }
        catch
        {
            if (created)
            {
                try
                {
                    if (File.Exists(temporaryPath))
                        File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger?.LogWarning(ex, "Could not remove partial DSAR export archive {TemporaryPath}", temporaryPath);
                }
            }
            throw;
        }
    }

    public Stream OpenRead(string storageKey) =>
        new FileStream(
            Resolve(storageKey),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    public bool Exists(string storageKey) => File.Exists(Resolve(storageKey));

    public void Delete(string storageKey)
    {
        var path = Resolve(storageKey);
        if (File.Exists(path))
            File.Delete(path);
    }

    public string Resolve(string storageKey)
    {
        if (string.IsNullOrEmpty(storageKey) || storageKey.Length != 32 || storageKey.Any(c => !Uri.IsHexDigit(c)))
            throw new InvalidOperationException("Invalid export storage key.");

        var path = Path.GetFullPath(Path.Combine(_root, storageKey));
        var rootWithSep = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid export storage path.");
        return path;
    }
}
