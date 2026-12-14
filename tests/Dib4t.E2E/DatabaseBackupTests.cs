using System.Globalization;
using System.Text.RegularExpressions;
using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;

namespace Dib4t.E2E;

/// <summary>
/// Settings → Base de Dados (PLAN.md §7.6, §10 Phase 5 step 3), on the seed: the statistics and the collection rows;
/// "Transferir Backup" saves a file holding exactly the seed, named after the browser's local time; "Restaurar Backup"
/// with the seed file asks for confirmation, says so and leaves exactly the seed; a file that is not a backup is
/// refused and nothing changes.
/// </summary>
public sealed partial class DatabaseBackupTests(E2EHarness harness) : E2ETest(harness)
{
    [Fact]
    public async Task The_tab_shows_the_database_information()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seed = Harness.Seed.ToSnapshot();
        var (session, database) = await OpenDatabaseAsync();

        var stats = await database.StatsAsync();
        var table = await database.TableAsync();

        stats.Select(s => s.Label).Should().Equal(
            "BASE DE DADOS", "VERSÃO MONGODB", "COLEÇÕES", "DOCUMENTOS", "TAMANHO DOS DADOS", "ARMAZENAMENTO EM DISCO", "ÍNDICES");
        Stat(stats, "VERSÃO MONGODB").Value.Should().Be("9.0.8");
        Stat(stats, "COLEÇÕES").Value.Should().Be("8");
        Stat(stats, "DOCUMENTOS").Value.Should().Be(Number(Harness.Seed.DocumentCount));
        Stat(stats, "DOCUMENTOS").Detail.Should().MatchRegex(@"^Tamanho médio \d+(\.\d+)? (B|KB)$");
        table[0].Should().Equal("Coleção", "Documentos", "Tamanho", "Tamanho médio", "Armazenamento", "Índices");
        table.Skip(1).Select(r => (r[0], r[1])).Should().Equal(
            seed.Collections.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Key, Number(c.Value.Count))));
        session.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task A_downloaded_backup_holds_exactly_the_seed()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seed = Harness.Seed.ToSnapshot();
        var (session, database) = await OpenDatabaseAsync();
        var before = DateTime.UtcNow.AddSeconds(-2);

        var notifications = await database.Notification.CountAsync();
        var (fileName, content) = await database.DownloadAsync();

        fileName.Should().MatchRegex(@"^dib4t-backup-\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d\.dibbak$");
        var lisbon = TimeZoneInfo.ConvertTimeToUtc(DateTime.ParseExact(fileName[13..32], "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon"));
        lisbon.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow.AddSeconds(2), "the browser's local time (Europe/Lisbon)");
        var backup = DibbakFile.Parse(content);
        backup.ToSnapshot().DiffFrom(seed).Should().BeEmpty("the file holds exactly the database");
        backup.Header.GetProperty("createdBy").GetString().Should().Be(FixtureUser);
        (await NotificationAsync(database, notifications)).Should().Be($"Backup criado com sucesso ({Bytes(content.Length)})");
        (await Unexpected(database).CountAsync()).Should().Be(0);
        session.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task Restoring_the_seed_file_asks_first_and_leaves_exactly_the_seed()
    {
        try
        {
            await Harness.LoadSeedAsync(Cancellation);
            var (session, database) = await OpenDatabaseAsync();
            // Something to replace: the restore must bring the prices back.
            await Harness.New.Database.GetCollection<MongoDB.Bson.BsonDocument>("prices").DeleteManyAsync(
                MongoDB.Driver.FilterDefinition<MongoDB.Bson.BsonDocument>.Empty, Cancellation);

            await database.ChooseFileAsync(Harness.Options.SeedBackup);
            await database.Dialog.WaitForAsync();
            var dialog = Lines(await database.Dialog.InnerTextAsync());
            var before = await database.Notification.CountAsync();
            await database.ConfirmAsync();
            var message = await NotificationAsync(database, before, TimeSpan.FromMinutes(2));
            await database.Result.WaitForAsync();

            var modified = File.GetLastWriteTime(Harness.Options.SeedBackup).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
            dialog.Should().Contain("Restaurar backup").And.Contain($"Ficheiro: {Path.GetFileName(Harness.Options.SeedBackup)}")
                .And.Contain($"Tamanho: {Bytes(new FileInfo(Harness.Options.SeedBackup).Length)}")
                .And.Contain(Dib4t.Client.Settings.RestoreTexts.SafetyNote, "the automatic pre-restore backup (§7.6)");
            dialog.Should().Contain(l => l.StartsWith("Modificado: ", StringComparison.Ordinal) && (TimeZoneInfo.Local.Id != "Europe/Lisbon" || l == $"Modificado: {modified}"));
            message.Should().Be($"Base de dados restaurada: 8 coleções, {Number(Harness.Seed.DocumentCount)} documentos.");
            (await Harness.New.SnapshotAsync(Cancellation)).DiffFrom(Harness.Seed.ToSnapshot()).Should().BeEmpty("the database is the restored file");
            session.Errors.Should().BeEmpty();
        }
        finally
        {
            await Harness.LoadSeedAsync(Cancellation);
        }
    }

    [Fact]
    public async Task A_file_that_is_not_a_backup_is_refused_and_nothing_changes()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var directory = Directory.CreateTempSubdirectory("dib4t-e2e-not-a-backup-");
        try
        {
            var text = Path.Combine(directory.FullName, "notas.txt");
            var garbage = Path.Combine(directory.FullName, "garbage.dibbak");
            await File.WriteAllTextAsync(text, "not a backup", Cancellation);
            await File.WriteAllTextAsync(garbage, "this is not a backup", Cancellation);
            var (session, database) = await OpenDatabaseAsync();

            await database.ChooseFileAsync(text);
            var extension = await NotificationAsync(database, 0);
            (await database.Dialog.CountAsync()).Should().Be(0);
            await database.ChooseFileAsync(garbage);
            await database.Dialog.WaitForAsync();
            var before = await database.Notification.CountAsync();
            await database.ConfirmAsync();
            var content = await NotificationAsync(database, before);

            (extension, content).Should().Be(("Selecione um ficheiro de backup (.dibbak).", "O ficheiro não é um backup válido da Dib4t."));
            (await Unexpected(database).CountAsync()).Should().Be(0, "a 400 is not an unexpected error");
            (await Harness.New.SnapshotAsync(Cancellation)).DiffFrom(Harness.Seed.ToSnapshot()).Should().BeEmpty();
            session.Errors.Where(e => !e.Contains("400", StringComparison.Ordinal)).Should().BeEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private async Task<(BrowserSession Session, NewDatabasePage Database)> OpenDatabaseAsync()
    {
        var session = await SignInAsync();
        var database = new NewDatabasePage(session.Page);
        await database.GotoAsync();
        return (session, database);
    }

    /// <summary>The text of the notification after the first <paramref name="before"/> ones, once it shows.</summary>
    private static async Task<string> NotificationAsync(NewDatabasePage database, int before, TimeSpan? timeout = null)
    {
        var next = database.Notification.Nth(before);
        await next.WaitForAsync(new() { Timeout = (float)(timeout ?? TimeSpan.FromSeconds(30)).TotalMilliseconds });
        return (await next.InnerTextAsync()).Trim();
    }

    private static Microsoft.Playwright.ILocator Unexpected(NewDatabasePage database) =>
        database.Notification.Filter(new() { HasTextString = "An anexpected error occurred" });

    private static (string Label, string Value, string Detail) Stat(IReadOnlyList<(string Label, string Value, string Detail)> stats, string label) =>
        stats.Single(s => s.Label == label);

    private static IReadOnlyList<string> Lines(string text) =>
        [.. text.Split('\n').Select(l => Whitespace().Replace(l, " ").Trim()).Where(l => l.Length > 0)];

    private static string Number(long value) => Dib4t.Client.Settings.DatabaseFormat.Number(value);

    private static string Bytes(long bytes) => Dib4t.Client.Settings.DatabaseFormat.Bytes(bytes);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
