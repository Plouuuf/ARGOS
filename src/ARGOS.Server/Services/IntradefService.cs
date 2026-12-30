using Argos.Shared.Contracts;
using static Argos.Server.Services.OdeDatabase;

namespace Argos.Server.Services;

/// <summary>
/// Intradef : pages de l'intranet. Tout le monde lit les pages publiées qui lui sont ouvertes ;
/// une page réservée n'est lisible que par les militaires ayant l'un de ses rôles (dossier CONCERTO).
/// Création, modification et suppression : administrateurs seulement.
/// </summary>
public sealed class IntradefService(OdeDatabase db, RealtimeHub hub)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static bool CanEdit(ArgosUserDto user)
        => user.Levels.Contains(AccessLevels.Administration) || user.Levels.Contains(AccessLevels.Developpeur) || AccessLevels.IsRhAdmin(user.Levels);

    /// <summary>Rôles du militaire connecté (dossier du profil choisi).</summary>
    private HashSet<string> RolesOf(ArgosUserDto user)
        => (ProfileService.DossierOf(db, user)?.Roles ?? []).ToHashSet(StringComparer.Ordinal);

    public static bool CanRead(IntradefPage page, IReadOnlySet<string> roles, bool editor)
        => editor || (page.Published && (page.Roles.Count == 0 || page.Roles.Any(roles.Contains)));

    public IntradefSnapshot Snapshot(ArgosUserDto user)
    {
        EnsureHome();
        var editor = CanEdit(user);
        var roles = RolesOf(user);
        var pages = db.Docs<IntradefPage>(RemiseTables.IntradefPages).OrderBy(p => p.Address, StringComparer.Ordinal).ToList();
        return new IntradefSnapshot
        {
            Pages = pages.Where(p => CanRead(p, roles, editor)).ToList(),
            Locked = pages.Where(p => p.Published && !CanRead(p, roles, editor))
                .Select(p => new IntradefLockedPage { Address = p.Address, Title = p.Title, Roles = p.Roles }).ToList(),
            CanEdit = editor,
            ServerTime = DateTimeOffset.UtcNow
        };
    }

    public async Task<OdeResult> SaveAsync(ArgosUserDto user, IntradefPage incoming)
    {
        if (!CanEdit(user)) return new OdeResult(false, "Seuls les administrateurs peuvent modifier les pages Intradef.");
        var address = IntradefAddress.Normalize(incoming.Address);
        var title = (incoming.Title ?? string.Empty).Trim();
        if (title.Length == 0) return new OdeResult(false, "Donne un titre à la page.");

        await _gate.WaitAsync();
        try
        {
            var pages = db.Docs<IntradefPage>(RemiseTables.IntradefPages);
            var existing = string.IsNullOrWhiteSpace(incoming.Id) ? null : pages.FirstOrDefault(p => p.Id == incoming.Id);
            if (pages.Any(p => p.Address == address && p.Id != existing?.Id))
                return new OdeResult(false, $"L'adresse {IntradefAddress.Display(address)} est déjà utilisée par une autre page.");
            var now = DateTimeOffset.UtcNow;
            var page = new IntradefPage
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                Address = address,
                Title = title,
                Content = incoming.Content ?? string.Empty,
                Roles = (incoming.Roles ?? []).Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.Ordinal).ToList(),
                Published = incoming.Published,
                CreatedAt = existing?.CreatedAt ?? now,
                UpdatedAt = now,
                UpdatedBy = user.DisplayName
            };
            db.SaveDoc(RemiseTables.IntradefPages, page.Id, now, page);
            Journal(user, existing is null ? "Page Intradef créée" : "Page Intradef modifiée", page);
            await NotifyAsync();
            return new OdeResult(true, null, page.Id);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OdeResult> DeleteAsync(ArgosUserDto user, string id)
    {
        if (!CanEdit(user)) return new OdeResult(false, "Seuls les administrateurs peuvent supprimer les pages Intradef.");
        if (db.GetDoc<IntradefPage>(RemiseTables.IntradefPages, id) is not { } page) return new OdeResult(false, "Page introuvable.");
        if (page.Address == IntradefAddress.Home) return new OdeResult(false, "La page d'accueil ne peut pas être supprimée.");
        db.DeleteDoc(RemiseTables.IntradefPages, id);
        Journal(user, "Page Intradef supprimée", page);
        await NotifyAsync();
        return new OdeResult(true);
    }

    /// <summary>Première ouverture : page d'accueil par défaut, à personnaliser par les administrateurs.</summary>
    private void EnsureHome()
    {
        if (db.Docs<IntradefPage>(RemiseTables.IntradefPages).Any(p => p.Address == IntradefAddress.Home)) return;
        var now = DateTimeOffset.UtcNow;
        var home = new IntradefPage
        {
            Id = Guid.NewGuid().ToString("N"),
            Address = IntradefAddress.Home,
            Title = "Portail Intradef",
            Content = """
                # Portail Intradef de la Section Chimera
                Bienvenue sur l'intranet de la Section Chimera. Cette page d'accueil se modifie avec le bouton « Modifier la page », réservé aux administrateurs.

                ## Rédiger une page
                - Un titre : # Titre
                - Un sous-titre : ## Sous-titre
                - Une liste : - élément
                - Du **texte en gras** : **texte**
                - Un lien vers une autre page : [[adresse-de-la-page|texte du lien]]
                """,
            CreatedAt = now,
            UpdatedAt = now,
            UpdatedBy = "CHIMERA"
        };
        db.SaveDoc(RemiseTables.IntradefPages, home.Id, now, home);
    }

    private void Journal(ArgosUserDto user, string action, IntradefPage page)
        => db.AddJournal(new JournalEntry
        {
            At = DateTimeOffset.UtcNow, UserId = user.UserId, UserName = user.DisplayName, Action = action,
            Target = IntradefAddress.Display(page.Address),
            Details = page.Roles.Count == 0 ? page.Title : $"{page.Title} (réservée : {string.Join(", ", page.Roles)})"
        });

    private Task NotifyAsync() => hub.BroadcastAsync(new RealtimeMessage(RealtimeTypes.IntradefChanged));
}
