using Dib4t.E2E.Harness;
using Dib4t.E2E.Pages.Blazor;
using Microsoft.Playwright;
using MongoDB.Bson;

namespace Dib4t.E2E;

/// <summary>
/// Settings (PLAN.md §7.2, §10 Phase 2): a user created, the automation price changed, a payment method and a printer
/// added through the settings page show their messages and save those documents; every other document stays the
/// seed's.
/// </summary>
public sealed class SettingsTests(E2EHarness harness) : E2ETest(harness)
{
    private const string NewUserEmail = "eva.teste@dib4t.local";
    private const string NewPaymentMethod = "Transferência a 45 dias";
    private const string NewPrinterIp = "127.0.0.9";

    [Fact]
    public async Task Settings_changes_show_their_messages_and_save_the_documents()
    {
        await Harness.LoadSeedAsync(Cancellation);
        var seeded = Harness.Seed.ToSnapshot();
        try
        {
            var session = await SignInAsync();
            var settings = new NewSettingsPage(session.Page);
            await settings.GotoAsync();
            var messages = new List<string>
            {
                await AfterAsync(settings, () => settings.CreateUserAsync("Eva Teste", NewUserEmail, "eva-pass-1", "Obras", "Leituras")),
                await AfterAsync(settings, () => settings.SetAutomationPriceAsync("32.5")),
            };
            var price = await settings.AutomationPriceAsync();
            await settings.AddPaymentMethodAsync(NewPaymentMethod);
            messages.Add(await AfterAsync(settings, () => settings.AddPrinterAsync(NewPrinterIp, "9100", "Produção")));
            var saved = await Harness.New.SnapshotAsync(Cancellation);

            messages.Should().Equal("Update bem sucedido!", "Preços atualizados com sucesso!", "Impressora guardada com sucesso!");
            price.Should().Be("32.5 €");
            var user = saved.Collections["users"].Single(u => u["email"] == NewUserEmail);
            user["name"].AsString.Should().Be("Eva Teste");
            user["password"].AsString.Should().MatchRegex(@"^\$2a\$10\$.{53}$", "a bcrypt hash");
            user["roles"].AsBsonArray.Where(r => r.IsString).Select(r => r.AsString).Should().Contain("canSeeObras").And.Contain("canSeeLeituras")
                .And.NotContain("canSeeDefinicoes", "only the ticked roles");
            saved.Collections["paymentmethods"].Should().ContainSingle(m => m["name"] == NewPaymentMethod);
            var printer = saved.Collections["printersettings"].Single(p => p["ip"] == NewPrinterIp);
            printer["port"].ToString().Should().Be("9100");
            saved.Collections["prices"].Should().Contain(p => p["automation"].ToDouble() == 32.5);
            session.Errors.Should().BeEmpty();

            Except(saved, Touched).DiffFrom(Except(seeded, Touched)).Should().BeEmpty("every other document stays the seed's");
        }
        finally
        {
            await Harness.LoadSeedAsync(Cancellation); // back to the seed for the other tests
        }
    }

    /// <summary>The shell step's open item (§10 Phase 1): on a phone the overlay drawer closes after choosing a page.</summary>
    [Fact]
    public async Task On_a_phone_the_menu_closes_after_choosing_settings()
    {
        var session = await SignInAsync(new ViewportSize { Width = 360, Height = 640 });
        var shell = new NewShell(session.Page);

        await shell.OpenMenu.ClickAsync();
        await shell.Menu.GetByText("Definições").ClickAsync();
        await session.Page.WaitForURLAsync("**/landing/settings");

        await session.Page.Locator(".settings-table tbody tr").First.WaitForAsync();
        await session.Page.WaitForFunctionAsync("() => getComputedStyle(document.getElementById('landing-drawer')).visibility === 'hidden'");
        (await shell.DrawerWidthAsync()).Should().Be(0);
    }

    /// <summary>The documents the scenario adds or changes (the prices document holds the automation price).</summary>
    private static bool Touched(string collection, BsonDocument d) =>
        collection == "prices"
        || (collection == "users" && d["email"] == NewUserEmail)
        || (collection == "paymentmethods" && d["name"] == NewPaymentMethod)
        || (collection == "printersettings" && d["ip"] == NewPrinterIp);

    /// <summary>Runs <paramref name="action"/> and returns the next notification's text.</summary>
    private static async Task<string> AfterAsync(NewSettingsPage settings, Func<Task> action)
    {
        var before = await settings.Notification.CountAsync();
        await action();
        var next = settings.Notification.Nth(before);
        await next.WaitForAsync(new() { Timeout = 15_000 });
        return (await next.InnerTextAsync()).Trim();
    }
}
