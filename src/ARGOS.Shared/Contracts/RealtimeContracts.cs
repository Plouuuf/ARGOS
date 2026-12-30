namespace Argos.Shared.Contracts;

/// <summary>
/// Message échangé sur la connexion temps réel (/ws), en JSON.
/// Premier message du client : { "type": "auth", "token": "…" }.
/// Le serveur répond « welcome » (ou « denied »), puis pousse ses notifications.
/// </summary>
public sealed record RealtimeMessage(
    string Type,
    string? Token = null,
    string? Title = null,
    string? Text = null,
    string? AppId = null);

public static class RealtimeTypes
{
    public const string Auth = "auth";
    public const string Welcome = "welcome";
    public const string Denied = "denied";
    public const string Ping = "ping";
    public const string Pong = "pong";

    /// <summary>Notification à afficher (coin de l'écran sur ordinateur, bandeau sur téléphone).</summary>
    public const string Notify = "notify";

    /// <summary>CONCERTO a changé (dossiers, comptes, comptes-rendus).</summary>
    public const string SigtaoChanged = "sigtao-changed";

    /// <summary>EUREKA a changé (documents, formations, questionnaires).</summary>
    public const string IliasChanged = "ilias-changed";

    /// <summary>La boîte aux lettres du destinataire a changé (envoyé à lui seul).</summary>
    public const string MailChanged = "mail-changed";

    /// <summary>« Mes documents » de l'utilisateur ont changé (envoyé à lui seul).</summary>
    public const string FilesChanged = "files-changed";

    /// <summary>La file de l'imprimante virtuelle a changé.</summary>
    public const string PrinterChanged = "printer-changed";

    /// <summary>Les pages Intradef ont changé.</summary>
    public const string IntradefChanged = "intradef-changed";

    /// <summary>Les ordres de mission d'OPÉRA ont changé.</summary>
    public const string OperaChanged = "opera-changed";
}
