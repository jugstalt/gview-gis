using System.Collections.Concurrent;

namespace gView.DataSources.Files;

/// <summary>
/// The scans of files by path, size and time of change: a file is read whole once to learn its classes, count and
/// envelope, not every time a map or a workflow opens it.
/// </summary>
public static class FileScanCache
{
    private const int MaxEntries = 256;

    private static readonly ConcurrentDictionary<(Type Format, string Path, long Length, DateTime Changed, int? Srs), FileScan> _scans = new();

    public static FileScan Get(IFileFormat format, string path, FileConnection connection, CancellationToken cancellationToken = default)
    {
        var file = new FileInfo(path);
        var key = (format.GetType(), file.FullName.ToLowerInvariant(), file.Length, file.LastWriteTimeUtc, connection.Srs);
        if (_scans.TryGetValue(key, out var scan))
        {
            return scan;
        }

        scan = format.Scan(file.FullName, connection, cancellationToken);
        if (_scans.Count >= MaxEntries)
        {
            _scans.Clear();
        }
        _scans[key] = scan;
        return scan;
    }
}
