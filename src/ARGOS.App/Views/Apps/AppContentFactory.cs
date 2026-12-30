using Argos.Shared.Contracts;
using Argos.ViewModels;
using Argos.ViewModels.Ilias;
using Argos.ViewModels.Mail;
using Argos.ViewModels.Accessoires;
using Argos.ViewModels.Sigtao;
using Argos.Views.Apps.Ilias;
using Argos.Views.Apps.Mail;
using Argos.Views.Apps.Accessoires;
using Argos.Views.Apps.Sigtao;
using Avalonia.Controls;

namespace Argos.Views.Apps;

/// <summary>
/// Crée le contenu d'une application (dans une fenêtre du bureau ou en plein écran sur téléphone).
/// Les applications pas encore développées affichent une page provisoire.
/// </summary>
public static class AppContentFactory
{
    public static Control Create(AppTileViewModel app, DesktopViewModel desktop)
        => desktop.IsCompactLayout && CreateMobile(app, desktop) is { } mobile ? mobile : CreateDesktop(app, desktop);

    /// <summary>Version iPhone dédiée (Views/Mobile), quand elle existe ; sinon la vue bureau est adaptée automatiquement.</summary>
    private static Control? CreateMobile(AppTileViewModel app, DesktopViewModel desktop) => app.Id switch
    {
        ArgosApps.Ilias => new Argos.Views.Mobile.Ilias.IliasMobileView { DataContext = new IliasAppViewModel(desktop) },
        ArgosApps.Sigtao => new Argos.Views.Mobile.Sigtao.SigtaoMobileView { DataContext = new SigtaoAppViewModel(desktop) },
        ArgosApps.Mail => new Argos.Views.Mobile.Mail.MailMobileView { DataContext = new MailAppViewModel(desktop) },
        ArgosApps.Explorateur => new Argos.Views.Mobile.Accessoires.ExplorateurMobileView { DataContext = new ExplorateurViewModel(desktop) },
        ArgosApps.BlocNotes => new Argos.Views.Mobile.Accessoires.BlocNotesMobileView { DataContext = new BlocNotesViewModel(desktop, app.Id, null) },
        ArgosApps.Calculatrice => new Argos.Views.Mobile.Accessoires.CalculatriceMobileView { DataContext = new CalculatriceViewModel() },
        ArgosApps.Corbeille => new Argos.Views.Mobile.Accessoires.CorbeilleMobileView { DataContext = new CorbeilleViewModel() },
        ArgosApps.Imprimante => new Argos.Views.Mobile.Accessoires.ImprimanteMobileView { DataContext = new ImprimanteViewModel(desktop) },
        ArgosApps.Parametres => new Argos.Views.Mobile.Accessoires.ParametresMobileView { DataContext = new ParametresViewModel(desktop) },
        _ => null
    };

    private static Control CreateDesktop(AppTileViewModel app, DesktopViewModel desktop) => app.Id switch
    {
        ArgosApps.Ilias => new IliasAppView { DataContext = new IliasAppViewModel(desktop) },
        ArgosApps.Mail => new MailAppView { DataContext = new MailAppViewModel(desktop) },
        ArgosApps.Sigtao => new SigtaoAppView { DataContext = new SigtaoAppViewModel(desktop) },
        ArgosApps.Ordres => new Argos.Views.Apps.Opera.OperaAppView { DataContext = new Argos.ViewModels.Opera.OperaAppViewModel(desktop) },
        ArgosApps.Navigateur => new Argos.Views.Apps.Intradef.IntradefAppView { DataContext = new Argos.ViewModels.Intradef.IntradefAppViewModel(desktop) },
        ArgosApps.Explorateur => new ExplorateurView { DataContext = new ExplorateurViewModel(desktop) },
        ArgosApps.BlocNotes => new BlocNotesView { DataContext = new BlocNotesViewModel(desktop, app.Id, null) },
        ArgosApps.Calculatrice => new CalculatriceView { DataContext = new CalculatriceViewModel() },
        ArgosApps.Corbeille => new CorbeilleView { DataContext = new CorbeilleViewModel() },
        ArgosApps.Imprimante => new ImprimanteView { DataContext = new ImprimanteViewModel(desktop) },
        ArgosApps.Parametres => new ParametresView { DataContext = new ParametresViewModel(desktop) },
        _ => new PlaceholderAppView { DataContext = app }
    };
}
