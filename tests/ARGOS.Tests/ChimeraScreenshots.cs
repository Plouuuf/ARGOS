using Argos.Shared.Contracts;
using Argos.ViewModels;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;

namespace Argos.Tests;

/// <summary>Captures des applications propres à CHIMERA : Intradef et OPÉRA (données fictives).</summary>
public class ChimeraScreenshots
{
    private static readonly string Folder = Environment.GetEnvironmentVariable("ARGOS_SCREENSHOTS")
                                            ?? Path.Combine(Path.GetTempPath(), "argos-screenshots");

    internal static void Capture(Control content, double width, double height, string name)
    {
        Directory.CreateDirectory(Folder);
        var window = new Window { Width = width, Height = height, Content = content };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame!.Save(Path.Combine(Folder, name + ".png"));
        window.Content = null;
        window.Close();
    }

    private static readonly ArgosUserDto Admin = new("1", "SGT DUPONT Jean", null, [AccessLevels.Sapeur, AccessLevels.Administration]);

    [AvaloniaFact]
    public void Navigateur_Intradef()
    {
        var previous = Argos.Services.ArgosSession.Current;
        Argos.Services.ArgosSession.Current = new Argos.Services.ArgosSession(Admin, "test");
        try
        {
            var now = DateTimeOffset.Now;
            Argos.Services.ArgosSession.Current.Intradef.Apply(new IntradefSnapshot
            {
                CanEdit = true,
                Pages =
                [
                    new IntradefPage
                    {
                        Id = "p1", Address = "portail", Title = "Portail Intradef", UpdatedAt = now, UpdatedBy = "SGT DUPONT Jean",
                        Content = "# Portail de la Section Chimera\nBienvenue sur l'intranet. Consulte le [[reglement-interieur|règlement intérieur]] avant ta première opération.\n\n## Accès rapides\n- [[doctrine/choc66|Doctrine CHOC66]]\n- [[annuaire|Annuaire des unités]]\n- **Rappel** : toute information est à diffusion restreinte."
                    },
                    new IntradefPage { Id = "p2", Address = "reglement-interieur", Title = "Règlement intérieur", UpdatedAt = now, UpdatedBy = "Admin", Content = "# Règlement" },
                    new IntradefPage { Id = "p3", Address = "doctrine/choc66", Title = "Doctrine CHOC66", Roles = ["CHOC66 – Bagheera"], UpdatedAt = now, UpdatedBy = "Admin", Content = "# Doctrine" }
                ],
                Locked = [new IntradefLockedPage { Address = "renseignement", Title = "Renseignement ROHUM", Roles = ["ROHUM"] }]
            });
            var desktop = new DesktopViewModel(Admin, null, () => { }, () => { });
            var vm = new Argos.ViewModels.Intradef.IntradefAppViewModel(desktop);
            Assert.True(vm.HasPage);
            Assert.Equal(4, vm.SiteMap.Count);
            Capture(new Argos.Views.Apps.Intradef.IntradefAppView { DataContext = vm }, 1180, 720, "intradef-portail");

            vm.Navigate("renseignement");
            Assert.True(vm.IsLocked);
            Capture(new Argos.Views.Apps.Intradef.IntradefAppView { DataContext = vm }, 1180, 520, "intradef-acces-refuse");

            vm.Navigate("doctrine/choc66");
            vm.EditCommand.Execute(null);
            Assert.True(vm.IsEditing);
            Assert.Contains(vm.EditRoles, r => r.Name == "CHOC66 – Bagheera" && r.IsChecked);
            Capture(new Argos.Views.Apps.Intradef.IntradefAppView { DataContext = vm }, 1180, 900, "intradef-edition");
            vm.Dispose();
        }
        finally
        {
            Argos.Services.ArgosSession.Current = previous;
        }
    }
}
