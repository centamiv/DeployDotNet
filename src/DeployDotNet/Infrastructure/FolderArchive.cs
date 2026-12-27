using System.Formats.Tar;
using System.IO.Compression;

namespace DeployDotNet.Infrastructure;

/// <summary>A local folder to upload: its files and subfolders, without links and operating system leftovers.</summary>
public sealed class FolderArchive
{
    private static readonly HashSet<string> Leftovers =
        new([".DS_Store", "Thumbs.db", "desktop.ini"], StringComparer.OrdinalIgnoreCase);

    private readonly DirectoryInfo _root;
    private readonly List<DirectoryInfo> _folders = [];
    private readonly List<FileInfo> _files = [];

    public int FileCount => _files.Count;
    public long TotalBytes { get; }

    /// <summary>Links are not followed: they could loop, or bring in files from outside the folder.</summary>
    public int SkippedLinks { get; private set; }

    /// <exception cref="IOException">The folder cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder cannot be read.</exception>
    public FolderArchive(string path)
    {
        _root = new DirectoryInfo(path);
        Scan(_root);
        TotalBytes = _files.Sum(f => f.Length);
    }

    private void Scan(DirectoryInfo folder)
    {
        foreach (var item in folder.EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            if (item.LinkTarget is not null) SkippedLinks++;
            else if (item is DirectoryInfo sub) { _folders.Add(sub); Scan(sub); }
            else if (item is FileInfo file && !Leftovers.Contains(file.Name)) _files.Add(file);
        }
    }

    /// <summary>Writes a .tar.gz with paths relative to the folder. Local owners and permissions are left out.</summary>
    public async Task WriteAsync(Stream output, CancellationToken ct = default)
    {
        await using var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
        await using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        foreach (var folder in _folders)
        {
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, Relative(folder) + "/")
            {
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                       UnixFileMode.GroupRead | UnixFileMode.GroupExecute,
            }, ct);
        }
        foreach (var file in _files)
        {
            await using var content = file.OpenRead();
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, Relative(file))
            {
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead,
                ModificationTime = file.LastWriteTimeUtc,
                DataStream = content,
            }, ct);
        }
    }

    private string Relative(FileSystemInfo item) =>
        Path.GetRelativePath(_root.FullName, item.FullName).Replace(Path.DirectorySeparatorChar, '/');
}
