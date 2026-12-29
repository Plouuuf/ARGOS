using Argos.Server.Services;
using Argos.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Argos.Server.Tests;

/// <summary>CONCERTO : rôles du dossier, synchronisés depuis Discord ou cochés à la main.</summary>
public sealed class ConcertoRolesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "chimera-roles-" + Guid.NewGuid().ToString("N"));
    private readonly OdeDatabase _db;
    private readonly SigtaoService _sigtao;
    private static readonly ArgosUserDto Admin = new("1", "Admin", null,
        [AccessLevels.Sapeur, AccessLevels.App(ArgosApps.Concerto), AccessLevels.RhAdmin]);

    private static readonly Dictionary<string, string> Mapping = new()
    {
        ["MEDIC"] = "r-medic",
        ["CHOC66 – Bagheera"] = "r-choc",
        ["Candidat"] = "r-candidat"
    };

    public ConcertoRolesTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new OdeDatabase(Path.Combine(_dir, "chimera.db"));
        var serverOptions = new OdeServiceTests.StaticMonitor<ArgosServerOptions>(new ArgosServerOptions { AccessKey = "test" });
        var oauth = new DiscordOAuthService(new OdeServiceTests.StaticMonitor<DiscordOAuthOptions>(new DiscordOAuthOptions()),
            new AuthSessionStore(), new PersistentDiscordSessionStore(serverOptions), NullLogger<DiscordOAuthService>.Instance);
        _sigtao = new SigtaoService(_db, new RealtimeHub(oauth, NullLogger<RealtimeHub>.Instance));
        var now = DateTimeOffset.UtcNow;
        _db.SaveDoc(OdeDatabase.RemiseTables.Military, "d1", now, new MilitaryRecord
        {
            Id = "d1", Nom = "Dupont", Prenom = "Jean", Grade = "Sergent", DiscordUserId = "42",
            Roles = ["Candidat", "ROHUM"], CreatedAt = now, UpdatedAt = now
        });
    }

    private MilitaryRecord Dossier => _db.GetDoc<MilitaryRecord>(OdeDatabase.RemiseTables.Military, "d1")!;

    [Fact]
    public async Task Synchronisation_Discord_ne_touche_que_les_roles_configures()
    {
        // Discord : MEDIC et CHOC66, plus de rôle Candidat. ROHUM (coché à la main, non configuré) reste.
        var diff = await _sigtao.SyncDiscordRolesAsync("42", ["r-medic", "r-choc", "autre"], Mapping);
        Assert.Contains("+ MEDIC", diff);
        Assert.Contains("− Candidat", diff);
        Assert.Equal(["ROHUM", "MEDIC", "CHOC66 – Bagheera"], Dossier.Roles);
        Assert.Contains(_db.Journal(50), j => j.Action == SigtaoJournal.Roles && j.UserName == "Synchronisation Discord");

        // Deuxième connexion identique : rien ne change.
        Assert.Empty(await _sigtao.SyncDiscordRolesAsync("42", ["r-medic", "r-choc"], Mapping));
    }

    [Fact]
    public async Task Saisie_a_la_main_tracee_dans_l_historique()
    {
        var record = Dossier;
        record.Roles = ["Candidat", "ROHUM", "Stage FGI", "Stage FGI", " "];
        Assert.True((await _sigtao.SaveMilitaryAsync(Admin, record)).Ok);
        Assert.Equal(["Candidat", "ROHUM", "Stage FGI"], Dossier.Roles);
        Assert.Contains(_db.Journal(50), j => j.Action == SigtaoJournal.DossierModifie && j.Details.Contains("+ Stage FGI"));
    }

    [Fact]
    public void Categories_des_roles()
    {
        Assert.Equal("Services", ChimeraRoles.CategoryOf("Instructeur : GAM 56"));
        Assert.Equal("Cursus", ChimeraRoles.CategoryOf("Stage ADT"));
        Assert.Equal(ChimeraRoles.NonClasse, ChimeraRoles.CategoryOf("Rôle inconnu"));
        Assert.Equal("CC1", BsppGrades.Short("Caporal-chef de 1re classe"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }
}
