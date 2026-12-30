using Argos.Server.Services;
using Argos.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Argos.Server.Tests;

/// <summary>Intradef : pages modifiables par les administrateurs, réservées par rôle.</summary>
public sealed class IntradefServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "chimera-intradef-" + Guid.NewGuid().ToString("N"));
    private readonly OdeDatabase _db;
    private readonly IntradefService _service;
    private static readonly ArgosUserDto Admin = new("1", "Admin", null, [AccessLevels.Sapeur, AccessLevels.Administration]);
    private static readonly ArgosUserDto Choc = new("2", "Opérateur CHOC", null, [AccessLevels.Sapeur]);
    private static readonly ArgosUserDto Gam = new("3", "Pilote GAM", null, [AccessLevels.Sapeur]);

    public IntradefServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new OdeDatabase(Path.Combine(_dir, "chimera.db"));
        var serverOptions = new TestOptions.StaticMonitor<ArgosServerOptions>(new ArgosServerOptions { AccessKey = "test" });
        var oauth = new DiscordOAuthService(new TestOptions.StaticMonitor<DiscordOAuthOptions>(new DiscordOAuthOptions()),
            new AuthSessionStore(), new PersistentDiscordSessionStore(serverOptions), NullLogger<DiscordOAuthService>.Instance);
        _service = new IntradefService(_db, new RealtimeHub(oauth, NullLogger<RealtimeHub>.Instance));
        var now = DateTimeOffset.UtcNow;
        _db.SaveDoc(OdeDatabase.RemiseTables.Military, "c", now, new MilitaryRecord { Id = "c", Nom = "A", DiscordUserId = "2", Roles = ["CHOC66 – Bagheera"], CreatedAt = now, UpdatedAt = now });
        _db.SaveDoc(OdeDatabase.RemiseTables.Military, "g", now, new MilitaryRecord { Id = "g", Nom = "B", DiscordUserId = "3", Roles = ["GAM 56 – Vaucluse"], CreatedAt = now, UpdatedAt = now });
    }

    [Fact]
    public async Task Pages_reservees_par_role_et_edition_admin()
    {
        // Page d'accueil créée d'office.
        Assert.Contains(_service.Snapshot(Choc).Pages, p => p.Address == IntradefAddress.Home);

        // Un joueur ne peut pas écrire.
        Assert.False((await _service.SaveAsync(Choc, new IntradefPage { Title = "X", Address = "x" })).Ok);

        var doctrine = await _service.SaveAsync(Admin, new IntradefPage
        {
            Title = "Doctrine CHOC66", Address = "https://intradef.chimera/Doctrine/CHOC 66", Content = "# Doctrine", Roles = ["CHOC66 – Bagheera"]
        });
        Assert.True(doctrine.Ok, doctrine.Error);
        Assert.Contains(_service.Snapshot(Choc).Pages, p => p.Address == "doctrine/choc-66");
        var gam = _service.Snapshot(Gam);
        Assert.DoesNotContain(gam.Pages, p => p.Address == "doctrine/choc-66");
        Assert.Contains(gam.Locked, p => p.Address == "doctrine/choc-66" && p.Title == "Doctrine CHOC66");

        // Adresse déjà prise, page d'accueil protégée.
        Assert.False((await _service.SaveAsync(Admin, new IntradefPage { Title = "Doublon", Address = "doctrine/choc-66" })).Ok);
        var home = _service.Snapshot(Admin).Pages.Single(p => p.Address == IntradefAddress.Home);
        Assert.False((await _service.DeleteAsync(Admin, home.Id)).Ok);

        // Dépubliée : invisible pour les joueurs, visible pour l'administrateur.
        var page = _service.Snapshot(Admin).Pages.Single(p => p.Id == doctrine.Id);
        page.Published = false;
        Assert.True((await _service.SaveAsync(Admin, page)).Ok);
        Assert.DoesNotContain(_service.Snapshot(Choc).Pages, p => p.Id == doctrine.Id);
        Assert.DoesNotContain(_service.Snapshot(Choc).Locked, p => p.Address == "doctrine/choc-66");
        Assert.True((await _service.DeleteAsync(Admin, doctrine.Id!)).Ok);
    }

    [Fact]
    public void Mise_en_forme_des_pages()
    {
        var blocks = IntradefMarkup.Parse("# Titre\nUn **mot** et [[doctrine/choc66|la doctrine]].\n\n- point");
        Assert.Equal(IntradefMarkup.BlockKind.Title, blocks[0].Kind);
        Assert.Equal(IntradefMarkup.BlockKind.Paragraph, blocks[1].Kind);
        Assert.Contains(blocks[1].Spans, s => s.Bold && s.Text == "mot");
        Assert.Contains(blocks[1].Spans, s => s.Link == "doctrine/choc66" && s.Text == "la doctrine");
        Assert.Equal(IntradefMarkup.BlockKind.Bullet, blocks[2].Kind);
        Assert.Equal("portail", IntradefAddress.Normalize("intradef.chimera/"));
        Assert.Equal("reglement-interieur", IntradefAddress.Normalize("Règlement intérieur"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }
}
