using Dib4t.Application.Common;
using Dib4t.Application.Database;
using Dib4t.Infrastructure.Backup;
using Dib4t.Infrastructure.Logging;
using Dib4t.Infrastructure.Tests.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Dib4t.Infrastructure.Tests.Backup;

/// <summary>
/// The daily backup of the new database (PLAN.md §12) with a fake clock and a fake database: file name and contents,
/// the newest N kept (other files never touched), no partial file on a failure, waiting for a running backup or
/// restore, catch-up at startup, the 03:00 Lisbon schedule, on by default in Production only.
/// </summary>
public sealed class ScheduledBackupServiceTests : IDisposable
{
    // 2027-03-31 01:00 UTC = 02:00 in Lisbon (WEST, UTC+1): the next 03:00 is 02:00 UTC.
    private static readonly DateTimeOffset Start = new(2027, 3, 31, 1, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NextThreeAm = new(2027, 3, 31, 2, 0, 0, TimeSpan.Zero);

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("dib4t-scheduled-test-");
    private readonly FakeTimeProvider _time = new(Start);
    private readonly RecordingLoggerProvider _logs = new();
    private readonly LoggerFactory _loggerFactory;
    private readonly FakeBackups _backups = new();
    private readonly DatabaseOperationLock _lock = new();
    private readonly ServiceProvider _services;

    public ScheduledBackupServiceTests()
    {
        _loggerFactory = new LoggerFactory([_logs]);
        _services = new ServiceCollection().AddScoped<IDatabaseBackupService>(_ => _backups).BuildServiceProvider();
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _services.Dispose();
        _loggerFactory.Dispose();
        _directory.Delete(recursive: true);
    }

    private ScheduledBackupService Service(string environment = "Production", int keep = 5, bool? enabled = null) => new(
        _services.GetRequiredService<IServiceScopeFactory>(), _lock,
        Options.Create(new BackupOptions { Directory = _directory.FullName, Keep = keep, Schedule = { Enabled = enabled } }),
        new TestEnvironment(environment), _time, _loggerFactory.CreateLogger<ScheduledBackupService>());

    private string[] FileNames() => [.. _directory.GetFiles().Select(f => f.Name).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task Writes_a_full_backup_named_after_the_utc_time_and_logs_it_as_a_job()
    {
        using var service = Service();

        var name = await service.RunOnceAsync(Cancellation);

        name.Should().Be("dib4t-scheduled-2027-03-31T01-00-00-000Z.dibbak");
        FileNames().Should().Equal(name);
        (await File.ReadAllBytesAsync(Path.Combine(_directory.FullName, name!), Cancellation)).Should().Equal(FakeBackups.Contents);
        _backups.CreatedBy.Should().Equal("backup agendado");
        _backups.CreatedAt.Should().Equal(Start.UtcDateTime);
        _lock.BusyWith.Should().BeNull("the lock is released after the backup");

        var finished = _logs.Entries.Should().ContainSingle(e => e.EventId == 215).Subject;
        finished.Level.Should().Be(LogLevel.Information);
        finished["FileName"].Should().Be(name);
        finished["Collections"].Should().Be(8);
        finished["Documents"].Should().Be(30_754L);
        LogCategoryMap.Resolve(finished.Category).Should().Be("Jobs");
        _logs.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Keeps_the_newest_scheduled_backups_and_never_touches_other_files()
    {
        string[] others = ["dib4t-backup-2026-01-01T10-00-00-000Z.dibbak", "dib4t-pre-restore-2020-01-01T10-00-00-000Z.dibbak", "notes.txt"];
        foreach (var other in others)
        {
            await File.WriteAllTextAsync(Path.Combine(_directory.FullName, other), "the owner's", Cancellation);
        }

        using var service = Service(keep: 2);
        var names = new List<string?>();
        for (var day = 0; day < 4; day++)
        {
            names.Add(await service.RunOnceAsync(Cancellation));
            _time.Advance(TimeSpan.FromDays(1));
        }

        FileNames().Should().Equal(others[0], others[1], names[2], names[3], others[2]);
    }

    [Theory]
    [InlineData(5, 5)] // full: the new one is written anyway and the oldest is deleted
    [InlineData(3, 4)] // fewer than 5: just one more, nothing deleted
    [InlineData(0, 1)]
    public async Task The_folder_never_holds_more_than_5_scheduled_backups(int before, int after)
    {
        var existing = Enumerable.Range(0, before)
            .Select(day => $"dib4t-scheduled-2027-03-{20 + day:00}T02-00-00-000Z.dibbak").ToList();
        foreach (var name in existing)
        {
            await File.WriteAllTextAsync(Path.Combine(_directory.FullName, name), "older", Cancellation);
        }

        using var service = Service(); // default options: Keep = 5
        var created = await service.RunOnceAsync(Cancellation);

        string[] expected = [.. existing.Skip(before + 1 - after), created!];
        FileNames().Should().Equal(expected);
        FileNames().Should().HaveCount(after);
    }

    [Fact]
    public async Task A_failure_is_an_Error_leaves_no_file_and_releases_the_lock()
    {
        _backups.FailAfterBytes = 100;
        using var service = Service();

        (await service.RunOnceAsync(Cancellation)).Should().BeNull();

        FileNames().Should().BeEmpty("a partial backup is never left under any name");
        var failed = _logs.Entries.Should().ContainSingle(e => e.EventId == 216).Subject;
        failed.Level.Should().Be(LogLevel.Error);
        failed["Directory"].Should().Be(_directory.FullName);
        _lock.BusyWith.Should().BeNull();
        service.Runs.Should().Be(1);
    }

    [Fact]
    public async Task Waits_while_a_restore_runs_then_backs_up()
    {
        var restore = _lock.TryAcquire(DatabaseOperationLock.Restore)!;
        using var service = Service();

        var run = service.RunOnceAsync(Cancellation);
        await WaitUntilAsync(() => _logs.Entries.Any(e => e.EventId == 213));
        _time.Advance(TimeSpan.FromMinutes(3));
        await Task.Delay(50, Cancellation);
        run.IsCompleted.Should().BeFalse("the restore still holds the database");
        FileNames().Should().BeEmpty();

        restore.Dispose();
        _time.Advance(TimeSpan.FromMinutes(1));

        (await run.WaitAsync(TimeSpan.FromSeconds(10), Cancellation)).Should().StartWith("dib4t-scheduled-2027-03-31T01-04-00");
        _logs.Entries.Where(e => e.EventId == 213).Should().ContainSingle("the wait is logged once")
            .Which["BusyWith"].Should().Be("restauro");
    }

    [Fact]
    public async Task At_startup_it_catches_up_when_there_is_no_recent_backup_then_runs_at_03_00_Lisbon_time()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory.FullName, "dib4t-scheduled-2027-03-30T00-59-59-000Z.dibbak"), "old", Cancellation);
        using var service = Service();

        await service.StartAsync(Cancellation);
        await WaitUntilAsync(() => service.Runs == 1);
        _logs.Entries.Should().ContainSingle(e => e.EventId == 212);

        await AdvanceUntilAsync(service, 2, NextThreeAm.AddMinutes(-1));
        _time.GetUtcNow().Should().BeOnOrAfter(NextThreeAm).And.BeBefore(NextThreeAm.AddSeconds(10));
        FileNames().Should().Contain("dib4t-scheduled-2027-03-31T02-00-00-000Z.dibbak");
        await service.StopAsync(Cancellation);
    }

    [Fact]
    public async Task No_catch_up_after_a_recent_backup()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory.FullName, "dib4t-scheduled-2027-03-30T02-00-00-000Z.dibbak"), "yesterday", Cancellation);
        using var service = Service();

        await service.StartAsync(Cancellation);
        await WaitUntilAsync(() => _logs.Entries.Any(e => e.EventId == 211));
        await Task.Delay(100, Cancellation);

        service.Runs.Should().Be(0);
        _logs.Entries.Should().NotContain(e => e.EventId == 212);
        await service.StopAsync(Cancellation);
    }

    [Theory]
    [InlineData("Development", null, false)]
    [InlineData("Testing", null, false)]
    [InlineData("Production", null, true)]
    [InlineData("Production", false, false)]
    [InlineData("Development", true, true)]
    public async Task On_by_default_in_Production_only(string environment, bool? enabled, bool runs)
    {
        using var service = Service(environment, enabled: enabled);

        await service.StartAsync(Cancellation);
        if (runs)
        {
            await WaitUntilAsync(() => service.Runs == 1);
            FileNames().Should().ContainSingle();
        }
        else
        {
            await WaitUntilAsync(() => _logs.Entries.Any(e => e.EventId == 210));
            service.Runs.Should().Be(0);
            FileNames().Should().BeEmpty();
        }

        await service.StopAsync(Cancellation);
    }

    [Fact]
    public void Options_default_to_03_00_Lisbon_and_five_backups()
    {
        var options = new BackupOptions();

        options.Keep.Should().Be(5);
        options.Schedule.At.Should().Be(new TimeOnly(3, 0));
        options.Schedule.FindTimeZone().Should().NotBeNull();
        new BackupOptions { Schedule = { TimeZone = "Nowhere/Atlantis" } }.Schedule.FindTimeZone().Should().BeNull();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, Cancellation);
        }

        condition().Should().BeTrue();
    }

    /// <summary>Moves the clock to <paramref name="start"/>, then one second at a time until the job has run.</summary>
    private async Task AdvanceUntilAsync(ScheduledBackupService service, int runs, DateTimeOffset start)
    {
        await Task.Delay(50, Cancellation); // the service is waiting for its next run
        _time.SetUtcNow(start);
        for (var i = 0; i < 600 && service.Runs < runs; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, Cancellation);
        }

        await WaitUntilAsync(() => service.Runs == runs);
    }

    private sealed class FakeBackups : IDatabaseBackupService
    {
        public static readonly byte[] Contents = [.. Enumerable.Range(0, 1000).Select(i => (byte)i)];

        public List<string?> CreatedBy { get; } = [];

        public List<DateTime> CreatedAt { get; } = [];

        public int? FailAfterBytes { get; set; }

        public async Task<BackupSummary> WriteBackupAsync(Stream output, string? createdBy, DateTime createdAt, CancellationToken cancellationToken)
        {
            CreatedBy.Add(createdBy);
            CreatedAt.Add(createdAt);
            if (FailAfterBytes is { } bytes)
            {
                await output.WriteAsync(Contents.AsMemory(0, bytes), cancellationToken);
                throw new TimeoutException("A timeout occurred after 30000ms selecting a server.");
            }

            await output.WriteAsync(Contents, cancellationToken);
            return new BackupSummary(8, 30_754);
        }

        public Task<Result<BackupContents>> ValidateAsync(Stream backup, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RestoreAdjustment>> ReplaceAsync(Stream backup, IRestoreProgress progress) => throw new NotSupportedException();

        public Task<RestoreVerification> VerifyAsync(BackupContents contents, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DatabaseInfo> GetInfoAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Dib4t.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
