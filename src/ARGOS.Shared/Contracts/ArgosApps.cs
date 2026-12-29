namespace Argos.Shared.Contracts;

/// <summary>
/// Identifiants des applications du bureau CHIMERA.
/// Les identifiants hérités d'ARGOS sont conservés pour ne pas perdre les données et les rôles :
/// sigtao = CONCERTO, ilias = EUREKA, mail = OUTLOOK.
/// </summary>
public static class ArgosApps
{
    public const string AdagioOde = "adagio-ode";
    public const string AdagioRemise = "adagio-remise";
    public const string Efibi = "efibi";
    public const string Ilias = "ilias";
    public const string Mail = "mail";
    public const string Mco = "mco";
    public const string Sigtao = "sigtao";

    // Applications CHIMERA.
    public const string Concerto = Sigtao;
    public const string Eureka = Ilias;
    public const string Outlook = Mail;
    public const string Ordres = "ordres";   // OPÉRA
    public const string Tak = "tak";
    public const string Navigateur = "navigateur";

    // Accessoires Windows (tous les utilisateurs de CHIMERA).
    public const string Explorateur = "explorateur";
    public const string BlocNotes = "bloc-notes";
    public const string Calculatrice = "calculatrice";
    public const string Corbeille = "corbeille";
    public const string Imprimante = "imprimante";
    public const string Parametres = "parametres";

    /// <summary>Fenêtre de prise d'appel, ouverte au décroché d'un 18 (pas d'icône sur le bureau).</summary>
    public const string PriseAppel = "prise-appel";
}
