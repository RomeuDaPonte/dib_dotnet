using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Dib4t.Server.Tests.Settings;
using Dib4t.Tests.Common;
using Dib4t.Tests.Common.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Dib4t.Server.Tests.Logging;

/// <summary>
/// Security review (PLAN.md §10 Phase 6), "no secrets in logs": every request that carries a password, a token or a
/// bcrypt hash (logins right and wrong, user create and password change, tokens valid and not, backup download and
/// restore of the users), then the whole log store is searched with <see cref="LogStoreSecretScan"/>. The full E2E
/// run ends with the same scan over its own store (<c>E2EHarness</c>).
/// </summary>
public sealed class NoSecretsInLogStoreTests(AppWithMongo app) : IClassFixture<AppWithMongo>
{
    private const string WrongPassword = "wrong-secret-pw-1";
    private const string NewUserPassword = "new-user-secret-1";
    private const string ChangedPassword = "changed-secret-2";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Requests_with_passwords_tokens_and_hashes_leave_none_of_them_in_the_log_store()
    {
        using var admin = app.CreateClient(TestUser.Admin);
        using var anonymous = app.Factory.CreateClient();

        // A backup holds every user's bcrypt hash; download it and restore it.
        var backup = await admin.GetByteArrayAsync(new Uri("/api/database/backup", UriKind.Relative), Cancellation);
        using (var content = new ByteArrayContent(backup))
        {
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var restored = await admin.PostAsync(new Uri("/api/database/restore", UriKind.Relative), content, Cancellation);
            restored.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var login = await ContractHttp.SendAsync(anonymous, HttpMethod.Post, "/api/account/login",
            JsonSerializer.Serialize(new { email = TestUser.Admin.Email, password = TestUser.Password }), null, Cancellation);
        login.Status.Should().Be(200);
        var token = login.Text;
        (await ContractHttp.SendAsync(anonymous, HttpMethod.Post, "/api/account/login",
            JsonSerializer.Serialize(new { email = TestUser.Admin.Email, password = WrongPassword }), null, Cancellation)).Status.Should().Be(400);

        var created = await ContractHttp.SendAsync(admin, HttpMethod.Post, "/api/account/create",
            $$"""{"name":"Fábio Segredos","email":"fabio.segredos@dib4t.local","password":"{{NewUserPassword}}","roles":["canSeeObras"],"fieldOfCompetencies":"Montagem"}""", null, Cancellation);
        created.Status.Should().Be(200);
        var id = JsonElement.Parse(created.Text).GetProperty("_id").GetString()!;
        (await ContractHttp.SendAsync(admin, HttpMethod.Put, "/api/account/" + id,
            $$"""{"name":"Fábio Segredos","email":"fabio.segredos@dib4t.local","password":"{{ChangedPassword}}","roles":["canSeeObras"],"fieldOfCompetencies":"Montagem"}""", null, Cancellation))
            .Status.Should().Be(200);
        (await ContractHttp.SendAsync(admin, HttpMethod.Get, "/api/account/users", null, null, Cancellation)).Status.Should().Be(200);
        (await ContractHttp.SendAsync(admin, HttpMethod.Get, "/api/account/" + id, null, null, Cancellation)).Status.Should().Be(200);

        (await ContractHttp.SendAsync(anonymous, HttpMethod.Get, "/api/account/me", null, token, Cancellation)).Status.Should().Be(200);
        var forged = token[..^4] + (token.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA");
        (await ContractHttp.SendAsync(anonymous, HttpMethod.Get, "/api/account/me", null, forged, Cancellation)).Status.Should().Be(400);
        (await ContractHttp.SendAsync(anonymous, HttpMethod.Get, "/api/database/info", null, token, Cancellation)).Status.Should().Be(200);

        var newHash = (await app.Database.GetCollection<BsonDocument>("users")
            .Find(new BsonDocument("_id", ObjectId.Parse(id))).SingleAsync(Cancellation))["password"].AsString;
        var marker = await ContractHttp.SendAsync(admin, HttpMethod.Get, "/api/account/roles", null, null, Cancellation);
        marker.Status.Should().Be(200);
        var rows = await LogStoreFile.WaitForAsync(app.LogStorePath,
            r => r.Any(x => x.Category == "Http" && x.Message.StartsWith("HTTP GET /api/account/roles", StringComparison.Ordinal)),
            cancellationToken: Cancellation);

        rows.Should().Contain(r => r.Category == "Auth", "the scan must cover the entries that are about these secrets");
        var findings = LogStoreSecretScan.Find(rows,
        [
            TestUser.Password, WrongPassword, NewUserPassword, ChangedPassword, token, forged, TestUser.PasswordHash, newHash,
            app.Factory.Services.GetRequiredService<IConfiguration>()["Jwt:Key"]!,
        ]);
        findings.Should().BeEmpty();
    }

    [Fact]
    public void The_scan_finds_a_jwt_a_bcrypt_hash_and_a_known_secret_wherever_they_are()
    {
        var at = DateTimeOffset.UnixEpoch;
        LogRow[] rows =
        [
            new(1, at, "Information", "Auth", null, "token eyJhbGciOiJIUzI1NiJ9.eyJfaWQiOiIxMjM0NTYifQ.c2lnbmF0dXJl", null, null, null, null),
            new(2, at, "Error", "App", null, "failed", "hash $2a$10$abcdefghijklmnopqrstuvABCDEFGHIJKLMNOPQRSTUVWXYZ01234", null, null, null),
            new(3, at, "Information", "Http", null, "ok", null, """{"Body":"pa\"ss-word-1"}""", null, null),
            new(4, at, "Information", "Http", null, "password ***", null, """{"password":"***"}""", null, "Ana"),
        ];

        var findings = LogStoreSecretScan.Find(rows, ["pa\"ss-word-1"]);

        findings.Should().HaveCount(3);
        findings[0].Should().StartWith("log row 1 (Auth, message): a JWT");
        findings[1].Should().StartWith("log row 2 (App, exception): a bcrypt hash");
        findings[2].Should().StartWith("log row 3 (Http, properties): the secret");
    }
}
