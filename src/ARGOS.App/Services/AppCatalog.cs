using Argos.Shared.Contracts;

namespace Argos.Services;

/// <summary>Application du bureau CHIMERA.</summary>
public sealed record AppDefinition(string Id, string Title, string Subtitle, string IconPath,
    bool Accessory = false, double Width = 980, double Height = 640, bool OnDesktop = true);

/// <summary>Applications du bureau, dans l'ordre des icônes (la Corbeille en premier, comme sur Windows).</summary>
public static class AppCatalog
{
    public static readonly IReadOnlyList<AppDefinition> All =
    [
        new(ArgosApps.Corbeille, "Corbeille", "Éléments supprimés de Mes documents", "Icons/corbeille.png", true, 760, 480),
        new(ArgosApps.Concerto, "CONCERTO", "Personnel, comptes-rendus et habilitations", "Icons/concerto.png"),
        new(ArgosApps.Eureka, "EUREKA", "Documentation et formations", "Icons/eureka.png"),
        new(ArgosApps.Tak, "TAK", "Gestion opérationnelle de la mission", "Icons/tak.png"),
        new(ArgosApps.Ordres, "OPÉRA", "Ordres de mission, plan de la zone et suivi", "Icons/ordres.png", false, 1180, 720),
        new(ArgosApps.Outlook, "OUTLOOK", "Messagerie", "Icons/outlook.png", true),
        new(ArgosApps.Navigateur, "Intradef", "Navigateur internet", "Icons/navigateur.png", true, 1100, 700),
        new(ArgosApps.Explorateur, "Explorateur de fichiers", "Mes documents", "Icons/explorateur.png", true, 940, 600),
        new(ArgosApps.BlocNotes, "Bloc-notes", "Notes et textes", "Icons/bloc-notes.png", true, 760, 560),
        new(ArgosApps.Calculatrice, "Calculatrice", "Calculatrice standard", "Icons/calculatrice.png", true, 340, 540),
        new(ArgosApps.Imprimante, "Imprimante", "Imprimante", "Icons/imprimante.png", true, 1000, 640, false),
        new(ArgosApps.Parametres, "Paramètres", "Paramètres Windows", "Icons/parametres.png", true, 960, 640, false)
    ];

    public static AppDefinition? Find(string id) => All.FirstOrDefault(a => a.Id == id);
}
