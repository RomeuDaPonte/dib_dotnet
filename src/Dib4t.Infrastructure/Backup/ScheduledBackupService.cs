using Dib4t.Application.Database;
using Dib4t.Infrastructure.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dib4t.Infrastructure.Backup;

/// <summary>
/// The daily backup of the new database (PLAN.md §12), inside the app: every day at
/// <see cref="ScheduledBackupOptions.At"/> (03:00, after the 02:00 log cleanup) in
/// <see cref="ScheduledBackupOptions.TimeZone"/> (Europe/Lisbon) it writes a full <c>.dibbak</c> (the same file as
/// "Transferir Backup" in Definições → Base de dados) named <c>dib4t-scheduled-&lt;UTC time&gt;.dibbak</c> to
/// <see cref="BackupOptions.Directory"/> (the NAS backup folder mounted at <c>/app/backups</c>) and keeps the newest
/// <see cref="BackupOptions.Keep"/> of them. Other files in the folder (pre-restore backups, files the owner put there)
/// are never deleted.
/// <para>
/// It holds the <see cref="DatabaseOperationLock"/> as a backup, so it never runs during a restore, and while a backup
/// or restore someone started is running it waits and tries again every
/// <see cref="ScheduledBackupOptions.BusyRetryInterval"/>. <b>Catch-up:</b> at startup it runs once when the newest
/// scheduled backup in the folder is more than 24 h old (or there is none), so a day the app or the NAS was off is
/// made up. A failure (database or folder not reachable, disk full) is logged as an Error and leaves no partial file;
/// the next try is at the next scheduled time. On by default in Production only
/// (<see cref="ScheduledBackupOptions.IsEnabledIn"/>). Log category <c>Jobs</c>. Times come from
/// <see cref="TimeProvider"/>, so tests move the clock.
/// </para>
/// </summary>
internal sealed partial class ScheduledBackupService(
    IServiceScopeFactory scopes,
    DatabaseOperationLock operationLock,
    IOptions<BackupOptions> options,
    IHostEnvironment environment,
    TimeProvider time,
    ILogger<ScheduledBackupService> logger) : BackgroundService
{
    public const string Prefix = "dib4t-scheduled-";

    /// <summary>The backup header's <c>createdBy</c> (a user's e-mail or name for the backups people make).</summary>
    public const string CreatedBy = "backup agendado";

    /// <summary>A scheduled backup older than this at startup is caught up at once.</summary>
    public static TimeSpan CatchUpAfter { get; } = TimeSpan.FromHours(24);

    private int _runs;

    /// <summary>Completed runs (successful or not) since start: lets tests wait for a scheduled run.</summary>
    public int Runs => Volatile.Read(ref _runs);

    /// <summary>
    /// One backup now, waiting while another backup or restore runs. Returns the file name, or
    /// <see langword="null"/> when it failed (logged).
    /// </summary>
    public async Task<string?> RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var held = await AcquireAsync(cancellationToken);
            return await BackupAsync(cancellationToken);
        }
        finally
        {
            Interlocked.Increment(ref _runs);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Schedule.IsEnabledIn(environment))
        {
            LogDisabled();
            return;
        }

        await Task.Yield(); // never on the host's start path
        var zone = settings.Schedule.FindTimeZone()!; // checked at startup (ValidateOnStart)
        LogScheduled(settings.Schedule.At, settings.Schedule.TimeZone, settings.ResolvedDirectory, settings.Keep);
        try
        {
            if (NewestBackup() is not { } last || time.GetUtcNow() - last > CatchUpAfter)
            {
                LogCatchUp();
                await RunOnceAsync(stoppingToken);
            }

            DateTimeOffset? previous = null;
            while (!stoppingToken.IsCancellationRequested)
            {
                var now = time.GetUtcNow();
                var next = LogCleanupSchedule.NextRun(now, previous, zone, settings.Schedule.At);
                await Task.Delay(next - now, time, stoppingToken);
                await RunOnceAsync(stoppingToken);
                previous = next; // a wake-up a few ms early must not make the same 03:00 due again
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutdown: a backup being written is left as nothing (its partial file is deleted)
        }
    }

    private async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        var waited = false;
        while (true)
        {
            if (operationLock.TryAcquire(DatabaseOperationLock.Backup) is { } held)
            {
                return held;
            }

            if (!waited)
            {
                LogBusy(operationLock.BusyWith);
                waited = true;
            }

            await Task.Delay(options.Value.Schedule.BusyRetryInterval, time, cancellationToken);
        }
    }

    private async Task<string?> BackupAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var directory = settings.ResolvedDirectory;
        var started = time.GetTimestamp();
        var createdAt = time.GetUtcNow().UtcDateTime;
        LogStarted(directory);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var backups = scope.ServiceProvider.GetRequiredService<IDatabaseBackupService>();
            BackupSummary? summary = null;
            var fileName = await BackupFolder.SaveAsync(directory, Prefix, settings.Keep,
                async output => summary = await backups.WriteBackupAsync(output, CreatedBy, createdAt, cancellationToken), createdAt);

            var megabytes = Math.Round(new FileInfo(Path.Combine(directory, fileName)).Length / (1024d * 1024d), 2);
            var elapsed = time.GetElapsedTime(started).TotalMilliseconds;
            LogFinished(fileName, summary!.Collections, summary.Documents, megabytes, elapsed);
            return fileName;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // any failure (database, folder, disk) is logged; the job keeps its schedule
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogFailed(exception, directory);
            return null;
        }
    }

    private DateTimeOffset? NewestBackup()
    {
        try
        {
            return BackupFolder.Newest(options.Value.ResolvedDirectory, Prefix);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null; // the run that follows reports the folder
        }
    }

    [LoggerMessage(EventId = 210, Level = LogLevel.Information, Message = "Scheduled backup is off in this environment (Backup:Schedule:Enabled)")]
    private partial void LogDisabled();

    [LoggerMessage(EventId = 211, Level = LogLevel.Information,
        Message = "Scheduled backup: every day at {At} ({TimeZone}) to {Directory}, the newest {Keep} kept")]
    private partial void LogScheduled(TimeOnly at, string timeZone, string directory, int keep);

    [LoggerMessage(EventId = 212, Level = LogLevel.Information, Message = "Scheduled backup: last one more than 24 h ago, catching up")]
    private partial void LogCatchUp();

    [LoggerMessage(EventId = 213, Level = LogLevel.Information, Message = "Scheduled backup waits: the database is busy with {BusyWith}")]
    private partial void LogBusy(string? busyWith);

    [LoggerMessage(EventId = 214, Level = LogLevel.Information, Message = "Scheduled backup started to {Directory}")]
    private partial void LogStarted(string directory);

    [LoggerMessage(EventId = 215, Level = LogLevel.Information,
        Message = "Scheduled backup finished: {FileName}, {Collections} collections, {Documents} documents, {SizeMB} MB in {ElapsedMs:0} ms")]
    private partial void LogFinished(string fileName, int collections, long documents, double sizeMB, double elapsedMs);

    [LoggerMessage(EventId = 216, Level = LogLevel.Error, Message = "Scheduled backup to {Directory} failed; next try at the next scheduled time")]
    private partial void LogFailed(Exception exception, string directory);
}
