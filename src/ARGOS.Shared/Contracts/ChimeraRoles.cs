namespace Argos.Shared.Contracts;

/// <summary>
/// Rôles du Discord de la Section Chimera, rangés par catégorie (dossier du personnel dans CONCERTO).
/// Un rôle peut venir de Discord (synchronisation) ou être coché à la main par un administrateur.
/// </summary>
public static class ChimeraRoles
{
    public sealed record Category(string Name, IReadOnlyList<string> Roles);

    public const string NonClasse = "Non classé";

    public static readonly IReadOnlyList<Category> Categories =
    [
        new("Affectation", ["CHOC66 – Bagheera", "GAM 56 – Vaucluse"]),
        new("Fonction(s)", ["CHOC : Team Leader", "CHOC : Assistant Team Leader", "CHOC : Opérateur",
                            "GAM : Pilote", "GAM : Chef de bord", "GAM : MECNAV", "GAM : Gunner"]),
        new("Qualification(s)", ["SHIELD", "BREACHER", "MEDIC", "TE", "JTAC/RTO", "MG", "UAV"]),
        new("Compétence(s)", ["ROHUM", "Interprète : Anglais", "Interprète : Espagnol", "Interprète : Arabe"]),
        new("Services", ["Bureau Recrutement", "Bureau Instruction", "Bureau Communication", "Instructeur : CHOC 66", "Instructeur : GAM 56"]),
        new("Cursus", ["Stage FGI", "Stage ADT", "Stage FPN"]),
        new("Divers", ["Soutiens", "Candidat", "Règlement approuvé", "Processus d'accueil"])
    ];

    public static IEnumerable<string> All => Categories.SelectMany(c => c.Roles);

    /// <summary>Catégorie d'un rôle (« Non classé » si le rôle n'est pas dans la liste).</summary>
    public static string CategoryOf(string role)
        => Categories.FirstOrDefault(c => c.Roles.Contains(role, StringComparer.Ordinal))?.Name ?? NonClasse;

    /// <summary>Ajouts et retraits entre deux listes de rôles : « + MEDIC », « − Candidat ».</summary>
    public static List<string> Diff(IEnumerable<string>? before, IEnumerable<string>? after)
    {
        var a = (before ?? []).ToHashSet(StringComparer.Ordinal);
        var b = (after ?? []).ToHashSet(StringComparer.Ordinal);
        return b.Except(a).Select(r => "+ " + r).Concat(a.Except(b).Select(r => "− " + r)).ToList();
    }
}
