using Argos.Server.Services;
using Argos.Shared.Contracts;
using Argos.Shared.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Argos.Server.Tests;

/// <summary>OPÉRA : numérotation, droits de rédaction, historique de la carte, diffusion et PDF.</summary>
public sealed class OperaServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "chimera-opera-" + Guid.NewGuid().ToString("N"));
    private readonly OdeDatabase _db;
    private readonly OperaService _service;
    private readonly OperaMapStore _maps;
    private readonly MailService _mail;
    private static readonly ArgosUserDto Admin = new("1", "CNE MARTIN", null, [AccessLevels.Sapeur, AccessLevels.Administration]);
    private static readonly ArgosUserDto Joueur = new("2", "SDT LEROY", null, [AccessLevels.Sapeur, AccessLevels.App(ArgosApps.Concerto)]);   // rôles configurés, sans celui d'OPÉRA

    public OperaServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new OdeDatabase(Path.Combine(_dir, "chimera.db"));
        var serverOptions = new TestOptions.StaticMonitor<ArgosServerOptions>(new ArgosServerOptions { AccessKey = "test" });
        var oauth = new DiscordOAuthService(new TestOptions.StaticMonitor<DiscordOAuthOptions>(new DiscordOAuthOptions()),
            new AuthSessionStore(), new PersistentDiscordSessionStore(serverOptions), NullLogger<DiscordOAuthService>.Instance);
        var hub = new RealtimeHub(oauth, NullLogger<RealtimeHub>.Instance);
        _maps = new OperaMapStore(new TestOptions.StaticMonitor<MapsOptions>(new MapsOptions { Folder = Path.Combine(_dir, "cartes") }));
        var webhooks = new DiscordWebhookService(new TestOptions.StaticMonitor<WebhookOptions>(new WebhookOptions()), NullLogger<DiscordWebhookService>.Instance);
        _mail = new MailService(_db, hub);
        _service = new OperaService(_db, hub, _maps, _mail, webhooks);
    }

    [Fact]
    public async Task Ordre_numerote_historique_et_diffusion()
    {
        Assert.False(_service.Snapshot(Joueur).CanEdit);
        Assert.True(_service.Snapshot(Admin).CanEdit);
        Assert.False((await _service.SaveAsync(Joueur, new MissionOrder { Titre = "Interdit" })).Ok);
        Assert.False((await _service.SaveAsync(Admin, new MissionOrder { Titre = "  " })).Ok);

        var created = await _service.SaveAsync(Admin, new MissionOrder
        {
            Titre = "Opération TRIDENT", MapId = "stratis",
            Markers = [new OperaMarker { Id = "o1", Kind = OperaKinds.Objectif, Label = "OBJ A", X = 1000, Y = 2000, Status = OperaEtats.NonAtteint }]
        });
        Assert.True(created.Ok, created.Error);
        var order = _service.Get(created.Id!)!;
        Assert.Matches(@"^OM \d{4}-001$", order.Numero);
        Assert.Contains(order.History, h => h.Text == "Ordre de mission créé.");
        Assert.Contains(order.History, h => h.Text.Contains("OBJ A") && h.Text.Contains("010 020"));

        // Suivi : objectif atteint, unité déplacée, statut de l'opération.
        order.Statut = OperaStatuts.EnCours;
        order.Markers[0].Status = OperaEtats.Atteint;
        order.Markers.Add(new OperaMarker { Kind = OperaKinds.Unite, Label = "Bagheera 1", X = 500, Y = 500 });
        order.History = [];                       // le poste ne peut pas réécrire l'historique
        Assert.True((await _service.SaveAsync(Admin, order)).Ok);
        order = _service.Get(created.Id!)!;
        Assert.Equal(1.0, order.Avancement);
        Assert.Contains(order.History, h => h.Text == "Objectif « OBJ A » : atteint.");
        Assert.Contains(order.History, h => h.Text == "Opération : En cours.");
        Assert.Contains(order.History, h => h.Text == "Ordre de mission créé.");
        Assert.All(order.Markers, m => Assert.False(string.IsNullOrEmpty(m.Id)));

        var unit = order.Markers.Single(m => m.Kind == OperaKinds.Unite);
        unit.X = 1500;
        Assert.True((await _service.SaveAsync(Admin, order)).Ok);
        Assert.Contains(_service.Get(created.Id!)!.History, h => h.Text == "Bagheera 1 déplacé(e) en 015 005.");

        // Deuxième ordre : numéro suivant.
        var second = await _service.SaveAsync(Admin, new MissionOrder { Titre = "Reconnaissance" });
        Assert.EndsWith("-002", _service.Get(second.Id!)!.Numero);

        // Diffusion : Discord non configuré, courriel avec PDF, trace d'export.
        var pdf = Convert.ToBase64String(MissionOrderPdf.Build(order, null, "CNE MARTIN", DateTimeOffset.Now));
        var discord = await _service.SendAsync(Admin, created.Id!, new OperaSendRequest { Mode = "Discord", Pdf = pdf });
        Assert.False(discord.Ok);
        var address = _mail.Snapshot(Joueur).Address;   // adresse attribuée à la première ouverture d'OUTLOOK
        var mail = await _service.SendAsync(Admin, created.Id!, new OperaSendRequest { Mode = "Courriel", Recipients = address, Pdf = pdf });
        Assert.True(mail.Ok, mail.Error);
        Assert.True((await _service.SendAsync(Joueur, created.Id!, new OperaSendRequest { LogOnly = true })).Ok);
        var sends = _service.Get(created.Id!)!.Sends;
        Assert.Equal(2, sends.Count);
        Assert.Contains(sends, s => s.Mode == "Courriel" && s.Recipients == address);
        Assert.Contains(sends, s => s.Mode == "PDF" && s.By == "SDT LEROY");

        // Suppression réservée aux rédacteurs.
        Assert.False((await _service.DeleteAsync(Joueur, second.Id!)).Ok);
        Assert.True((await _service.DeleteAsync(Admin, second.Id!)).Ok);
        Assert.Single(_service.Snapshot(Joueur).Orders);
    }

    [Fact]
    public void Cartes_et_pdf()
    {
        // Sans copie sur le serveur : quadrillage seul.
        Assert.False(_maps.Info("altis").HasTiles);
        Assert.Empty(_maps.Available());
        var folder = Path.Combine(_dir, "cartes", "altis");
        Directory.CreateDirectory(Path.Combine(folder, "2", "1"));
        File.WriteAllText(Path.Combine(folder, "index.json"),
            """{"tileSize":256,"factorX":0.0083,"factorY":0.0083,"minZoom":0,"maxZoom":5,"sizeInMeters":30720,"extension":"png"}""");
        File.WriteAllBytes(Path.Combine(folder, "2", "1", "3.png"), [1, 2, 3]);
        Assert.True(_maps.Info("altis").HasTiles);
        Assert.Equal(["altis"], _maps.Available());
        Assert.NotNull(_maps.Tile("altis", 2, 1, 3));
        Assert.Null(_maps.Tile("altis", 2, 1, 4));
        Assert.Null(_maps.Tile("../etc", 2, 1, 3));

        var order = new MissionOrder
        {
            Numero = "OM 2027-001", Titre = "Opération « ÉCLIPSE » – test œuvre",
            Situation = string.Join("\n", Enumerable.Range(1, 120).Select(i => $"- Ligne de situation numéro {i} avec des accents éèàç.")),
            Markers = [new OperaMarker { Kind = OperaKinds.Objectif, Label = "OBJ A", X = 100, Y = 200 }]
        };
        var image = new PdfImage(Enumerable.Repeat((byte)200, 40 * 20 * 3).ToArray(), 40, 20);
        var bytes = MissionOrderPdf.Build(order, image, "CNE MARTIN", DateTimeOffset.Now);
        var text = System.Text.Encoding.Latin1.GetString(bytes);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
        Assert.Contains("/Subtype /Image", text);
        Assert.Matches(@"/Count [3-9]", text);          // texte long : plusieurs pages
        Assert.Equal(new byte[] { 0xC9, 0x9C, 0x96 }, SimplePdf.WinAnsi("Éœ–"));
        Assert.True(SimplePdf.Wrap(new string('a', 400), 10, 200).Count > 1);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { /* fichiers encore ouverts */ }
    }
}
