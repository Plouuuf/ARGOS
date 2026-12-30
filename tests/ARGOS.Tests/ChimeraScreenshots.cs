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

    internal static MissionOrder SampleOrder()
    {
        var now = DateTimeOffset.Now;
        return new MissionOrder
        {
            Id = "om1", Numero = "OM 2026-004", Titre = "Opération TRIDENT – reprise de l'aérodrome de Molos",
            DateOperation = "2027-01-09", Heure = "20:30", Statut = OperaStatuts.EnCours, MapId = "altis",
            Commandement = "CNE MARTIN (Bagheera 6)", Unites = "CHOC66 – Bagheera, GAM 56 – Vaucluse",
            Situation = "## Ennemi\n- Section d'infanterie motorisée retranchée sur l'aérodrome.\n- Appui possible d'un BMP-2.\n## Amis\n- GAM 56 en appui aéromobile depuis Kavala.",
            Mission = "Le groupement CHOC66 **s'empare** de l'aérodrome de Molos le J à H+2 afin de permettre l'arrivée de la force principale.",
            Execution = "## Idée de manœuvre\nInfiltration de nuit par le nord-ouest, appui feu depuis le point haut, assaut en deux temps.\n## Phases\n- Phase 1 : mise en place (H à H+1).\n- Phase 2 : assaut OBJ A puis OBJ B.\n- Phase 3 : réorganisation et tenue.",
            Moyens = "- 2 Caracal (GAM 56)\n- 1 équipe MEDIC\n- Appui UAV",
            Transmissions = "- Fréquence principale : 43,0\n- Indicatifs : Bagheera 6, Vaucluse 1\n- Mot de code d'assaut : ÉCLIPSE",
            CreatedBy = "CNE MARTIN", UpdatedBy = "SGT DUPONT Jean", CreatedAt = now.AddDays(-2), UpdatedAt = now,
            Markers =
            [
                new OperaMarker { Id = "u1", Kind = OperaKinds.Unite, Label = "Bagheera 1", X = 25350, Y = 20900, Status = OperaEtats.EnCours },
                new OperaMarker { Id = "u2", Kind = OperaKinds.Unite, Label = "Bagheera 2", X = 25900, Y = 21250, Status = OperaEtats.Atteint },
                new OperaMarker { Id = "u3", Kind = OperaKinds.Unite, Label = "Vaucluse 1", X = 24600, Y = 20300, Status = OperaEtats.Prevu },
                new OperaMarker { Id = "o1", Kind = OperaKinds.Objectif, Label = "OBJ A", X = 26400, Y = 21600, Status = OperaEtats.Atteint, Note = "Tour de contrôle" },
                new OperaMarker { Id = "o2", Kind = OperaKinds.Objectif, Label = "OBJ B", X = 26900, Y = 21900, Status = OperaEtats.NonAtteint, Note = "Hangars est" },
                new OperaMarker { Id = "p1", Kind = OperaKinds.Point, Label = "PC", X = 24900, Y = 20650 },
                new OperaMarker { Id = "a1", Kind = OperaKinds.Annotation, Label = "Contact 21:42 – BMP-2", X = 27250, Y = 22300 }
            ],
            Lines =
            [
                new OperaLine { Id = "l1", Kind = OperaKinds.Itineraire, Label = "Axe BLEU", Points = [new(24700, 20400), new(25300, 20950), new(26300, 21500)] },
                new OperaLine { Id = "l2", Kind = OperaKinds.Zone, Label = "Zone d'assaut", Points = [new(26100, 21300), new(27200, 21500), new(27100, 22200), new(26200, 22050)] }
            ],
            History =
            [
                new OperaHistoryEntry { At = now.AddMinutes(-50), By = "CNE MARTIN", Text = "Opération : En cours." },
                new OperaHistoryEntry { At = now.AddMinutes(-20), By = "SGT DUPONT Jean", Text = "Objectif « OBJ A » : atteint." },
                new OperaHistoryEntry { At = now.AddMinutes(-5), By = "SGT DUPONT Jean", Text = "Annotation en 272 223 : Contact 21:42 – BMP-2" }
            ],
            Sends = [new OperaSend { At = now.AddDays(-1), By = "CNE MARTIN", Mode = "Discord", Recipients = "Salon Discord OPÉRA" }]
        };
    }

    [AvaloniaFact]
    public async Task Opera_OrdresDeMission()
    {
        var previous = Argos.Services.ArgosSession.Current;
        Argos.Services.ArgosSession.Current = new Argos.Services.ArgosSession(Admin, "test");
        try
        {
            var order = SampleOrder();
            var second = new MissionOrder { Id = "om2", Numero = "OM 2026-005", Titre = "Reconnaissance de Stratis", DateOperation = "2027-01-16", Heure = "21:00", MapId = "stratis" };
            var done = new MissionOrder { Id = "om3", Numero = "OM 2026-003", Titre = "Escorte de convoi – Tanoa", DateOperation = "2026-12-19", Statut = OperaStatuts.Termine, MapId = "tanoa" };
            Argos.Services.ArgosSession.Current.Opera.Apply(new OperaSnapshot { CanEdit = true, DiscordEnabled = true, Orders = [order, second, done] });
            Argos.Services.ArgosSession.Current.Mail.Apply(new MailSnapshot
            {
                Directory =
                [
                    new MailDirectoryEntry { Address = "jean.dupont@chimera.intradef", Name = "DUPONT Jean", Grade = "SGT", Unite = "CHOC66 – Bagheera" },
                    new MailDirectoryEntry { Address = "luc.martin@chimera.intradef", Name = "MARTIN Luc", Grade = "CNE", Unite = "CHOC66 – Bagheera" },
                    new MailDirectoryEntry { Address = "paul.henry@chimera.intradef", Name = "HENRY Paul", Grade = "LTN", Unite = "GAM 56 – Vaucluse" }
                ]
            });
            var desktop = new DesktopViewModel(Admin, null, () => { }, () => { });
            var vm = new Argos.ViewModels.Opera.OperaAppViewModel(desktop);
            Assert.True(vm.HasOrder);
            Assert.Equal("OM 2026-004", vm.Header);
            Assert.Equal(3, vm.Orders.Count);
            Capture(new Argos.Views.Apps.Opera.OperaAppView { DataContext = vm }, 1280, 860, "opera-ordre");

            vm.Tab = "Carte";
            vm.Select("o2");
            Assert.True(vm.HasSelectedMarker);
            Capture(new Argos.Views.Apps.Opera.OperaAppView { DataContext = vm }, 1280, 860, "opera-carte");

            // Pose d'un objectif puis passage d'OBJ B à « Atteint » : l'avancement suit.
            vm.MarkerStatus = OperaEtats.Atteint;
            Assert.Equal(100, vm.Progress);
            vm.Tool = OperaKinds.Unite;
            vm.MapClick(25000, 21000, false);
            Assert.Equal(8, vm.Order!.Markers.Count);
            Assert.True(vm.IsDirty);

            vm.Tab = "Diffusion";
            vm.CheckUnitCommand.Execute("CHOC66 – Bagheera");
            Assert.Equal("2 destinataire(s) sélectionné(s)", vm.RecipientsSummary);
            Capture(new Argos.Views.Apps.Opera.OperaAppView { DataContext = vm }, 1280, 760, "opera-diffusion");

            // PDF avec la carte rendue hors écran.
            var image = await Argos.Views.Apps.Opera.OperaMapControl.RenderAsync(vm);
            Assert.NotNull(image);
            var pdf = Argos.Shared.Pdf.MissionOrderPdf.Build(vm.Order!, image, "SGT DUPONT Jean", DateTimeOffset.Now);
            Assert.StartsWith("%PDF-1.4", System.Text.Encoding.ASCII.GetString(pdf, 0, 8));
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(Path.Combine(Folder, "opera-ordre.pdf"), pdf);

            // Téléphone : la liste, puis l'ordre en plein écran avec retour.
            var phone = new Argos.ViewModels.Opera.OperaAppViewModel(desktop);
            Capture(new Argos.Views.Apps.Opera.OperaAppView { DataContext = phone }, 390, 780, "opera-telephone-liste");
            phone.Open(phone.Orders[0].Order);
            Assert.False(phone.ShowingList);
            Capture(new Argos.Views.Apps.Opera.OperaAppView { DataContext = phone }, 390, 780, "opera-telephone-ordre");
            phone.Tab = "Carte";
            Capture(new Argos.Views.Apps.Opera.OperaAppView { DataContext = phone }, 390, 780, "opera-telephone-carte");
            phone.Dispose();
            vm.Dispose();
        }
        finally
        {
            Argos.Services.ArgosSession.Current = previous;
        }
    }
}
