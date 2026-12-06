using System.Globalization;

namespace Dib4t.Infrastructure.Backup;

/// <summary>
/// A folder of backups the server writes itself (the automatic pre-restore backups, PLAN.md §7.6, and the scheduled
/// backups, §12): each file is named <c>&lt;prefix&gt;&lt;UTC time&gt;.dibbak</c>, written under a temporary name and renamed
/// once complete, so the folder never holds a partial backup under a final name. Only the files of one prefix are
/// pruned: a backup the owner put in the folder is never deleted.
/// </summary>
internal static class BackupFolder
{
    private const string StampFormat = "yyyy-MM-dd'T'HH-mm-ss-fff'Z'";

    /// <summary>The length of a formatted stamp (<c>2026-11-22T10-15-30-123Z</c>).</summary>
    private const int StampLength = 24;

    /// <summary>
    /// Writes a new backup for <paramref name="createdAt"/> with <paramref name="write"/>, then deletes the oldest files
    /// of <paramref name="prefix"/> beyond <paramref name="keep"/>. Returns the file name.
    /// </summary>
    public static async Task<string> SaveAsync(string directory, string prefix, int keep, Func<Stream, Task> write, DateTime createdAt)
    {
        ArgumentNullException.ThrowIfNull(write);
        Directory.CreateDirectory(directory);

        var stamp = DateTime.SpecifyKind(createdAt, DateTimeKind.Utc).ToString(StampFormat, CultureInfo.InvariantCulture);
        var fileName = $"{prefix}{stamp}{DibbakFormat.FileExtension}";
        for (var copy = 1; File.Exists(Path.Combine(directory, fileName)); copy++)
        {
            fileName = $"{prefix}{stamp}-{copy}{DibbakFormat.FileExtension}";
        }

        var partial = Path.Combine(directory, $".{fileName}.partial");
        try
        {
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await write(file);
                await file.FlushAsync();
            }

            File.Move(partial, Path.Combine(directory, fileName));
        }
        catch
        {
            File.Delete(partial);
            throw;
        }

        Prune(directory, prefix, keep);
        return fileName;
    }

    /// <summary>
    /// The UTC time in the name of the newest file of <paramref name="prefix"/>, or <see langword="null"/> when the
    /// folder holds none (or does not exist).
    /// </summary>
    public static DateTimeOffset? Newest(string directory, string prefix)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        DateTimeOffset? newest = null;
        foreach (var file in Files(directory, prefix))
        {
            var name = Path.GetFileName(file);
            if (name.Length < prefix.Length + StampLength)
            {
                continue;
            }

            var stamp = name.AsSpan(prefix.Length, StampLength);
            if (DateTime.TryParseExact(stamp, StampFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time)
                && (newest is null || time > newest))
            {
                newest = new DateTimeOffset(time, TimeSpan.Zero);
            }
        }

        return newest;
    }

    private static IEnumerable<string> Files(string directory, string prefix) =>
        Directory.EnumerateFiles(directory, $"{prefix}*{DibbakFormat.FileExtension}");

    /// <summary>Keeps the newest <paramref name="keep"/> files of <paramref name="prefix"/> (the names sort by time).</summary>
    private static void Prune(string directory, string prefix, int keep)
    {
        var old = Files(directory, prefix)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Skip(keep);
        foreach (var file in old)
        {
            File.Delete(file);
        }
    }
}
