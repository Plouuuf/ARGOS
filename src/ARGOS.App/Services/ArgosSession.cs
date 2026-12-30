using Argos.Shared.Contracts;

namespace Argos.Services;

/// <summary>Session ouverte sur ce poste : utilisateur, accès au serveur et données partagées.</summary>
public sealed class ArgosSession
{
    public ArgosSession(ArgosUserDto user, string token)
    {
        User = user;
        Token = token;
        Api = new ApiClient(token);
        Sigtao = new SigtaoStore(Api);
        Ilias = new IliasStore(Api);
        Mail = new MailStore(Api);
        Files = new FilesStore(Api);
        Printer = new PrinterStore(Api);
        Intradef = new RemoteStore<IntradefSnapshot>(Api, "api/intradef/state", "Intradef");
        Opera = new RemoteStore<OperaSnapshot>(Api, "api/opera/state", "OPÉRA");
    }

    /// <summary>Session courante (null sur l'écran de verrouillage et de connexion).</summary>
    public static ArgosSession? Current { get; set; }

    public ArgosUserDto User { get; set; }
    public string Token { get; }
    public ApiClient Api { get; }
    public SigtaoStore Sigtao { get; }
    public IliasStore Ilias { get; }
    public MailStore Mail { get; }
    public FilesStore Files { get; }
    public PrinterStore Printer { get; }
    public RemoteStore<IntradefSnapshot> Intradef { get; }
    public RemoteStore<OperaSnapshot> Opera { get; }

    /// <summary>Nom d'opérateur en majuscules.</summary>
    public string OperatorName => User.DisplayName.Trim().ToUpperInvariant();

    public bool HasLevel(string level) => User.Levels.Contains(level);
}
