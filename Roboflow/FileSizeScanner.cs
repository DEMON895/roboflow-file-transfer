namespace Roboflow;

public sealed record ScanProgress(long Files, long Folders, long Bytes, string CurrentPath);

public sealed record FileSizeScanResult(
    long TotalBytes,
    long FileCount,
    long FolderCount,
    int ErrorCount,
    IReadOnlyList<(string Path, long Bytes)> LargestFiles);

public sealed class FileSizeScanner
{
    public Task<FileSizeScanResult> ScanAsync(
        IReadOnlyList<TransferItem> sources,
        Action<ScanProgress> reportProgress,
        CancellationToken cancellationToken) =>
        Task.Run(() => Scan(sources, reportProgress, cancellationToken), cancellationToken);

    private static FileSizeScanResult Scan(
        IReadOnlyList<TransferItem> sources,
        Action<ScanProgress> reportProgress,
        CancellationToken cancellationToken)
    {
        long bytes = 0;
        long files = 0;
        long folders = 0;
        var errors = 0;
        var largestFiles = new List<(string Path, long Bytes)>(5);
        var directories = new Stack<string>();
        var lastReport = System.Diagnostics.Stopwatch.StartNew();

        void Report(string path, bool force = false)
        {
            if (force || lastReport.ElapsedMilliseconds >= 150)
            {
                reportProgress(new ScanProgress(files, folders, bytes, path));
                lastReport.Restart();
            }
        }

        void AddFile(string path)
        {
            try
            {
                var length = new FileInfo(path).Length;
                files++;
                bytes += length;
                if (largestFiles.Count < 5 || length > largestFiles[^1].Bytes)
                {
                    largestFiles.Add((path, length));
                    largestFiles.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
                    if (largestFiles.Count > 5)
                        largestFiles.RemoveAt(5);
                }
            }
            catch (IOException) { errors++; }
            catch (UnauthorizedAccessException) { errors++; }
            Report(path);
        }

        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.IsDirectory)
                directories.Push(source.Path);
            else
                AddFile(source.Path);

            while (directories.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = directories.Pop();
                folders++;
                Report(directory);

                IEnumerable<string> entries;
                try
                {
                    entries = Directory.EnumerateFileSystemEntries(directory);
                    foreach (var entry in entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            var attributes = File.GetAttributes(entry);
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                                continue;
                            if ((attributes & FileAttributes.Directory) != 0)
                                directories.Push(entry);
                            else
                                AddFile(entry);
                        }
                        catch (IOException) { errors++; }
                        catch (UnauthorizedAccessException) { errors++; }
                        Report(entry);
                    }
                }
                catch (IOException) { errors++; }
                catch (UnauthorizedAccessException) { errors++; }
            }
        }

        Report(string.Empty, force: true);
        return new FileSizeScanResult(bytes, files, folders, errors, largestFiles);
    }
}
