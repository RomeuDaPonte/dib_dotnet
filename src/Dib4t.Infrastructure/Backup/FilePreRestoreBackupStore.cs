using System.ComponentModel.DataAnnotations;
using Dib4t.Application.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Dib4t.Infrastructure.Backup;

/// <summary>The server's backup folder (<c>Backup:*</c>, the section of the scheduled backups too; PLAN.md §7.6, §12).</summary>
public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    /// <summary>
    /// Folder of the automatic pre-restore backups and of the scheduled backups: <c>/app/backups</c> in the container
    /// (in production a NAS folder mounted there, <c>appsettings.json</c>), <c>backups</c> next to the server in
    /// Development; a relative path is relative to the working directory. Empty: a folder in the system's temporary
    /// directory.
    /// </summary>
    public string Directory { get; set; } = string.Empty;

    /// <summary>How many automatic pre-restore backups are kept (the oldest are deleted).</summary>
    [Range(1, 1000)]
    public int PreRestoreKeep { get; set; } = 5;

    /// <summary>
    /// How many scheduled backups the folder holds at most: after each new one, the oldest beyond this are deleted (with
    /// 5 already there, the new one is written and the oldest goes; with fewer, nothing is deleted).
    /// </summary>
    [Range(1, 1000)]
    public int Keep { get; set; } = 5;

    /// <summary>The daily backup (<see cref="ScheduledBackupService"/>), section <c>Backup:Schedule</c>.</summary>
    public ScheduledBackupOptions Schedule { get; set; } = new();

    /// <summary>The configured folder, or the default one.</summary>
    public string ResolvedDirectory => Path.GetFullPath(
        string.IsNullOrWhiteSpace(Directory) ? Path.Combine(Path.GetTempPath(), "dib4t-backups") : Directory);
}

/// <summary>Section <c>Backup:Schedule</c> (PLAN.md §12): a full backup every day at <see cref="At"/> in <see cref="TimeZone"/>.</summary>
public sealed class ScheduledBackupOptions
{
    /// <summary>
    /// Default: on in Production only, so development and test servers never write backups on their own. Set
    /// <c>false</c> to switch it off in Production, <c>true</c> to try it elsewhere.
    /// </summary>
    public bool? Enabled { get; set; }

    /// <summary>Local time of the daily backup: after the 02:00 log cleanup, so they never overlap.</summary>
    public TimeOnly At { get; set; } = new(3, 0);

    /// <summary>IANA time zone of <see cref="At"/> (the container runs in UTC).</summary>
    [Required]
    public string TimeZone { get; set; } = "Europe/Lisbon";

    /// <summary>While a backup or restore someone started is running, the scheduled backup tries again this often.</summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "01:00:00")]
    public TimeSpan BusyRetryInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Whether the daily backup runs in <paramref name="environment"/>.</summary>
    public bool IsEnabledIn(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return Enabled ?? environment.IsProduction();
    }

    /// <summary>The time zone, or <see langword="null"/> when the system does not know it.</summary>
    public TimeZoneInfo? FindTimeZone() =>
        TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out var zone) ? zone : null;
}

/// <summary>
/// <see cref="IPreRestoreBackupStore"/> on the file system: <c>dib4t-pre-restore-&lt;UTC time&gt;.dibbak</c>, written
/// under a temporary name and renamed once complete, so the folder never holds a partial backup under a final name.
/// </summary>
internal sealed class FilePreRestoreBackupStore(IOptions<BackupOptions> options) : IPreRestoreBackupStore
{
    public const string Prefix = "dib4t-pre-restore-";

    public Task<string> SaveAsync(Func<Stream, Task> write, DateTime createdAt) =>
        BackupFolder.SaveAsync(options.Value.ResolvedDirectory, Prefix, options.Value.PreRestoreKeep, write, createdAt);
}
