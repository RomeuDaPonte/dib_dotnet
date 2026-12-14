using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;
using MongoDB.Bson;

namespace Dib4t.E2E;

/// <summary>
/// Entities (PLAN.md §7.2, §10 Phase 2): an entity created and an existing one edited show their messages and rows and
/// save those values; a duplicate name is refused ("Nome de entidade já registado"); every other document stays the
/// seed's.
/// </summary>
public sealed class EntitiesTests(E2EHarness harness) : E2ETest(harness)
{
    private const string NewName = "Entidade E2E Teste, Lda.";

    [Fact]
    public async Task Entity_changes_show_their_messages_and_save_the_documents()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        // Names and conditions without surrounding spaces: the page finds them by their accessible (trimmed) names.
        static bool Plain(BsonValue value) => value.AsString == value.AsString.Trim() && !value.AsString.Contains("  ", StringComparison.Ordinal);
        var edited = seeded.Collections["entities"].Where(e => Plain(e["name"])).OrderBy(e => e["name"].AsString, StringComparer.Ordinal).First();
        var editedId = edited["_id"].AsObjectId;
        var condition = seeded.Collections["paymentmethods"].Select(m => m["name"]).First(Plain).AsString;
        var created = new EntityValues(NewName, "509 999 990", "Rua do Teste, 1", "4000-999", "Porto", "Cliente e Fornecedor", condition);
        var changes = new EntityValues(edited["name"].AsString, "500000000", "Avenida Nova, 2", "4100-001", "Matosinhos", "Cliente", condition);
        try
        {
            var session = await SignInAsync();
            var entities = new NewEntitiesPage(session.Page);
            await entities.GotoAsync();
            var messages = new List<string>
            {
                await AfterAsync(entities, () => entities.CreateAsync(created)),
                await AfterAsync(entities, () => entities.EditAsync(changes.Name, changes)),
            };
            await session.Page.ReloadAsync();
            await entities.GotoAsync();
            var row = await entities.RowAsync(NewName);
            messages.Add(await AfterAsync(entities, () => entities.CreateAsync(created with { Location = "Outra" })));
            var saved = await Harness.New.SnapshotAsync(Cancellation);

            messages.Should().Equal("Entidade guardada com sucesso!", "Update bem sucedido!", "Nome de entidade já registado");
            row.Take(3).Should().Equal(NewName, "Porto", "Cliente e Fornecedor");
            var added = saved.Collections["entities"].Should().ContainSingle(d => d["name"] == NewName, "the duplicate is not saved").Subject;
            (added["location"].AsString, added["type"].AsString, added["paymentCondition"].AsString).Should().Be(("Porto", "Cliente e Fornecedor", condition));
            var changed = saved.Collections["entities"].Single(d => d["_id"] == editedId);
            (changed["name"].AsString, changed["location"].AsString, changed["type"].AsString).Should().Be((edited["name"].AsString, "Matosinhos", "Cliente"));

            bool Touched(string c, BsonDocument d) => c == "entities" && (d["name"] == NewName || d["_id"] == editedId);
            Except(saved, Touched).DiffFrom(Except(seeded, Touched)).Should().BeEmpty("every other document stays the seed's");
        }
        finally
        {
            await Harness.LoadSeedAsync(Cancellation); // back to the seed for the other tests
        }
    }

    /// <summary>Runs <paramref name="action"/> and returns the next notification's text.</summary>
    private static async Task<string> AfterAsync(NewEntitiesPage page, Func<Task> action)
    {
        var before = await page.Notification.CountAsync();
        await action();
        var next = page.Notification.Nth(before);
        await next.WaitForAsync(new() { Timeout = 15_000 });
        return (await next.InnerTextAsync()).Trim();
    }
}
