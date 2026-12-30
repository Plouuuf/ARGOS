using System.Collections.ObjectModel;
using System.Text.Json;
using Argos.Services;
using Argos.Shared.Contracts;
using Argos.Shared.Pdf;
using Avalonia.Platform.Storage;

namespace Argos.ViewModels.Opera;

/// <summary>Ce dont la carte d'OPÉRA a besoin : l'ordre affiché, le calque, l'outil et les actions de l'utilisateur.</summary>
public interface IOperaMapHost
{
    MissionOrder? Order { get; }
    OperaMapInfo MapInfo { get; }
    string Tool { get; }
    string? SelectedId { get; }
    bool CanEdit { get; }
    IReadOnlyList<OperaPoint> DraftLine { get; }
    void MapClick(double x, double y, bool doubleClick);
    void Select(string? id);
    void MoveMarker(string id, double x, double y, bool finished);
    void FinishLine();
    void CancelDraft();
    event Action? Redraw;
}

public sealed class OperaOrderRow(MissionOrder order, Action<OperaOrderRow> select) : ViewModelBase
{
    private bool _isSelected;
    public MissionOrder Order { get; } = order;
    public string Numero => Order.Numero;
    public string Titre => Order.Titre;
    public string DateText => string.IsNullOrWhiteSpace(Order.DateOperation) ? "Date à définir"
        : DateTime.TryParse(Order.DateOperation, out var d) ? $"{d:dd/MM/yyyy}{(string.IsNullOrWhiteSpace(Order.Heure) ? "" : " " + Order.Heure)}" : Order.DateOperation;
    public string Statut => Order.Statut;
    public string StatutColor => Order.Statut switch { OperaStatuts.EnCours => "#C25E00", OperaStatuts.Termine => "#2E7D32", _ => "#0063B1" };
    public string MapName => OperaMaps.Find(Order.MapId).Name;
    public double Avancement => Order.Avancement * 100;
    public bool HasObjectifs => Order.Objectifs > 0;
    public string AvancementText => Order.Objectifs == 0 ? "Aucun objectif" : $"{Order.ObjectifsAtteints}/{Order.Objectifs} objectifs";
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
    private RelayCommand? _select;
    public RelayCommand SelectCommand => _select ??= new RelayCommand(() => select(this));
}

public sealed class OperaMarkerRow(OperaMarker marker, bool selected, Action<string> select)
{
    public OperaMarker Marker { get; } = marker;
    public string Label => string.IsNullOrWhiteSpace(Marker.Label) ? Marker.Kind : Marker.Label;
    public string Kind => Marker.Kind;
    public string Grid => OperaMaps.Grid(Marker.X, Marker.Y);
    public string Status => Marker.Kind is OperaKinds.Unite or OperaKinds.Objectif ? Marker.Status : string.Empty;
    public string StatusColor => OperaAppViewModel.StatusColor(Marker.Status);
    public bool IsSelected { get; } = selected;
    public RelayCommand SelectCommand => new(() => select(Marker.Id));
}

public sealed record OperaHistoryRow(string When, string Text, string By);

public sealed class OperaTool(string id, string label, string glyph, string help) : ViewModelBase
{
    private bool _isSelected;
    public string Id { get; } = id;
    public string Label { get; } = label;
    public string Glyph { get; } = glyph;
    public string Help { get; } = help;
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
    public RelayCommand? Command { get; set; }
}

public sealed record OperaUnitChoice(string Name, RelayCommand Command);

public sealed class OperaRecipient(MailDirectoryEntry entry) : ViewModelBase
{
    private bool _isChecked;
    public MailDirectoryEntry Entry { get; } = entry;
    public string Name => string.IsNullOrWhiteSpace(Entry.Grade) ? Entry.Name : $"{Entry.Grade} {Entry.Name}";
    public string Address => Entry.Address;
    public string Unite => string.IsNullOrWhiteSpace(Entry.Unite) ? "Sans affectation" : Entry.Unite;
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}

/// <summary>
/// OPÉRA : ordres de mission de la Section Chimera. Liste des ordres, rédaction (ordre en cinq paragraphes),
/// plan de la zone d'opérations sur carte ARMA 3 avec suivi de l'avancement, export PDF, envoi Discord et courriel.
/// </summary>
public sealed class OperaAppViewModel : ViewModelBase, IOperaMapHost, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private MissionOrder? _draft;
    private string? _selectedId;
    private bool _isDirty;
    private string _tab = "Ordre";
    private string _tool = "select";
    private string? _selectedMarkerId;
    private readonly List<OperaPoint> _draftLine = [];
    private string? _message;
    private bool _messageIsError;
    private bool _isBusy;
    private string _search = string.Empty;
    private string _filter = "Tous";
    private string _extraRecipients = string.Empty;
    private string _recipientSearch = string.Empty;
    private readonly Dictionary<string, OperaMapInfo> _mapInfos = [];
    private string? _remoteChange;

    public OperaAppViewModel(DesktopViewModel desktop)
    {
        NewCommand = new RelayCommand(NewOrder, () => CanEdit);
        SaveCommand = new RelayCommand(() => _ = SaveAsync(), () => CanEdit && _draft is not null && !_isBusy);
        RevertCommand = new RelayCommand(Revert, () => _draft is not null && _isDirty);
        DeleteCommand = new RelayCommand(() => ConfirmDelete = true, () => CanEdit && !string.IsNullOrEmpty(_draft?.Id) && !_isBusy);
        ConfirmDeleteCommand = new RelayCommand(() => { ConfirmDelete = false; _ = DeleteAsync(); });
        CancelDeleteCommand = new RelayCommand(() => ConfirmDelete = false);
        DuplicateCommand = new RelayCommand(Duplicate, () => CanEdit && _draft is not null);
        TabCommand = new RelayCommand(p => Tab = p as string ?? "Ordre");
        ToolCommand = new RelayCommand(p => Tool = p as string ?? "select");
        FilterCommand = new RelayCommand(p => Filter = p as string ?? "Tous");
        DeleteMarkerCommand = new RelayCommand(DeleteSelectedMarker, () => CanEdit && _selectedMarkerId is not null);
        FinishLineCommand = new RelayCommand(FinishLine, () => _draftLine.Count >= 2);
        ExportCommand = new RelayCommand(() => _ = ExportAsync(), () => _draft is not null && !_isBusy);
        DiscordCommand = new RelayCommand(() => _ = SendAsync("Discord"), () => CanEdit && DiscordEnabled && !string.IsNullOrEmpty(_draft?.Id) && !_isBusy);
        MailCommand = new RelayCommand(() => _ = SendAsync("Courriel"), () => !string.IsNullOrEmpty(_draft?.Id) && !_isBusy);
        CheckUnitCommand = new RelayCommand(p => CheckUnit(p as string));
        ClearRecipientsCommand = new RelayCommand(() => { foreach (var r in Recipients) r.IsChecked = false; OnPropertyChanged(nameof(RecipientsSummary)); });

        if (ArgosSession.Current is { } session)
        {
            session.Opera.Changed += OnStoreChanged;
            if (!session.Opera.IsLoaded) _ = session.Opera.RefreshAsync();
            session.Mail.Changed += BuildRecipients;
            if (!session.Mail.IsLoaded) _ = session.Mail.RefreshAsync();
        }
        InitTools();
        OnStoreChanged();
        BuildRecipients();
    }

    private RemoteStore<OperaSnapshot>? Store => ArgosSession.Current?.Opera;
    private OperaSnapshot Snapshot => Store?.Snapshot ?? new OperaSnapshot();

    public IStorageProvider? Storage { get; set; }

    /// <summary>Rendu de la carte pour le PDF (fourni par la vue ; absent dans les tests).</summary>
    public Func<MissionOrder, OperaMapInfo, Task<PdfImage?>>? RenderMap { get; set; }

    public event Action? Redraw;

    // ===== Affichage étroit (téléphone) : la liste, puis l'ordre en plein écran =====

    private bool _isCompact;
    private bool _showingList = true;
    public bool IsCompact
    {
        get => _isCompact;
        set { if (SetProperty(ref _isCompact, value)) NotifyLayout(); }
    }
    public bool ShowingList { get => _showingList; private set { if (SetProperty(ref _showingList, value)) NotifyLayout(); } }
    public bool ListVisible => !_isCompact || _showingList;
    public bool DetailVisible => !_isCompact || !_showingList;
    public bool IsWide => !_isCompact;
    public bool CanEditWide => CanEdit && !_isCompact;
    public RelayCommand BackToListCommand => _backToList ??= new RelayCommand(() => ShowingList = true);
    private RelayCommand? _backToList;

    private void NotifyLayout()
    {
        foreach (var n in new[] { nameof(ListVisible), nameof(DetailVisible), nameof(IsWide), nameof(CanEditWide) }) OnPropertyChanged(n);
    }

    // ===== Liste des ordres =====

    public ObservableCollection<OperaOrderRow> Orders { get; } = [];
    public bool HasOrders => Orders.Count > 0;
    public bool NoOrders => Orders.Count == 0 && Store?.IsLoaded == true;
    public string? LoadError => Store?.LastError;
    public bool HasLoadError => !string.IsNullOrEmpty(LoadError);
    public bool CanEdit => Snapshot.CanEdit;
    public bool IsReadOnly => !CanEdit;
    public bool DiscordEnabled => Snapshot.DiscordEnabled;
    public string RightsText => CanEdit ? "Rédaction autorisée" : "Lecture seule : rôle OPÉRA requis pour rédiger";

    public string Search { get => _search; set { if (SetProperty(ref _search, value)) BuildOrders(); } }
    public string Filter
    {
        get => _filter;
        set
        {
            if (!SetProperty(ref _filter, value)) return;
            foreach (var n in new[] { nameof(IsFilterTous), nameof(IsFilterPrevu), nameof(IsFilterEnCours), nameof(IsFilterTermine) }) OnPropertyChanged(n);
            BuildOrders();
        }
    }
    public bool IsFilterTous => _filter == "Tous";
    public bool IsFilterPrevu => _filter == OperaStatuts.Prevu;
    public bool IsFilterEnCours => _filter == OperaStatuts.EnCours;
    public bool IsFilterTermine => _filter == OperaStatuts.Termine;

    private void OnStoreChanged()
    {
        var fresh = Snapshot.Orders.FirstOrDefault(o => o.Id == _selectedId);
        if (_draft is not null && !string.IsNullOrEmpty(_draft.Id))
        {
            if (fresh is null)
            {
                if (Store?.IsLoaded == true && !_isDirty) Load(null);
            }
            else if (!_isDirty) Load(fresh);
            else if (fresh.UpdatedAt > (_baseUpdatedAt ?? DateTimeOffset.MinValue) && fresh.UpdatedBy != ArgosSession.Current?.User.DisplayName)
                RemoteChange = $"{fresh.UpdatedBy} a modifié cet ordre à {fresh.UpdatedAt.ToLocalTime():HH:mm}. Enregistrer remplacera sa version ; « Annuler » recharge la sienne.";
        }
        else if (_draft is null && Snapshot.Orders.Count > 0 && _selectedId is null)
        {
            // Ouverture : l'opération en cours, sinon la prochaine prévue, sinon la plus récente.
            var first = Snapshot.Orders.FirstOrDefault(o => o.Statut == OperaStatuts.EnCours)
                        ?? Snapshot.Orders.Where(o => o.Statut == OperaStatuts.Prevu).OrderBy(o => o.DateOperation).FirstOrDefault()
                        ?? Snapshot.Orders[0];
            Load(first);
        }
        BuildOrders();
        foreach (var n in new[] { nameof(CanEdit), nameof(CanEditWide), nameof(IsReadOnly), nameof(DiscordEnabled), nameof(RightsText), nameof(LoadError), nameof(HasLoadError),
                                  nameof(NoOrders), nameof(MapSourceText) })
            OnPropertyChanged(n);
        RaiseCommands();
    }

    private void BuildOrders()
    {
        Orders.Clear();
        var search = TextSearch.Normalize(_search);
        foreach (var o in Snapshot.Orders)
        {
            if (_filter != "Tous" && o.Statut != _filter) continue;
            if (search.Length > 0 && !TextSearch.Normalize($"{o.Numero} {o.Titre} {o.Unites}").Contains(search)) continue;
            Orders.Add(new OperaOrderRow(o, row => Open(row.Order)) { IsSelected = o.Id == _selectedId });
        }
        OnPropertyChanged(nameof(HasOrders));
        OnPropertyChanged(nameof(NoOrders));
    }

    private DateTimeOffset? _baseUpdatedAt;

    public void Open(MissionOrder order)
    {
        ShowingList = false;
        if (_isDirty && _draft?.Id == order.Id) return;
        Load(order);
        BuildOrders();
    }

    private void Load(MissionOrder? order)
    {
        _draft = order is null ? null : Clone(order);
        _selectedId = order?.Id;
        _baseUpdatedAt = order?.UpdatedAt;
        _selectedMarkerId = null;
        _draftLine.Clear();
        RemoteChange = null;
        IsDirty = false;
        RefreshAll();
        _ = EnsureMapInfoAsync(_draft?.MapId);
    }

    private static MissionOrder Clone(MissionOrder o) => JsonSerializer.Deserialize<MissionOrder>(JsonSerializer.Serialize(o, Json), Json)!;

    private void NewOrder()
    {
        var order = new MissionOrder
        {
            Titre = "Nouvel ordre de mission",
            DateOperation = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"),
            Heure = "20:30",
            MapId = OperaMaps.All[0].Id,
            Commandement = ArgosSession.Current?.User.DisplayName ?? string.Empty,
            Situation = "## Ennemi\n- \n\n## Amis\n- \n\n## Terrain et météo\n- ",
            Mission = "Qui, quoi, où, quand, pour quoi faire.",
            Execution = "## Idée de manœuvre\n\n## Phases\n- Phase 1 : \n- Phase 2 : \n\n## Missions des unités\n- ",
            Moyens = "- Véhicules : \n- Soutien santé : \n- Appuis : ",
            Transmissions = "- Fréquence principale : \n- Indicatifs : \n- Mots de code : "
        };
        _draft = order;
        _selectedId = null;
        _baseUpdatedAt = null;
        _selectedMarkerId = null;
        _draftLine.Clear();
        RemoteChange = null;
        IsDirty = true;
        Tab = "Ordre";
        ShowingList = false;
        RefreshAll();
        BuildOrders();
        _ = EnsureMapInfoAsync(order.MapId);
    }

    private void Duplicate()
    {
        if (_draft is null) return;
        var copy = Clone(_draft);
        copy.Id = string.Empty;
        copy.Numero = string.Empty;
        copy.Titre = _draft.Titre + " (copie)";
        copy.Statut = OperaStatuts.Prevu;
        copy.History = [];
        copy.Sends = [];
        foreach (var m in copy.Markers.Where(m => m.Kind == OperaKinds.Objectif)) m.Status = OperaEtats.NonAtteint;
        foreach (var m in copy.Markers.Where(m => m.Kind == OperaKinds.Unite)) m.Status = OperaEtats.Prevu;
        foreach (var m in copy.Markers) m.Id = string.Empty;
        foreach (var l in copy.Lines) l.Id = string.Empty;
        _draft = copy;
        _selectedId = null;
        _baseUpdatedAt = null;
        IsDirty = true;
        RefreshAll();
        BuildOrders();
        Info("Copie prête : modifie-la puis enregistre-la.");
    }

    private void Revert()
    {
        var original = Snapshot.Orders.FirstOrDefault(o => o.Id == _draft?.Id);
        Load(original);
        BuildOrders();
    }

    // ===== Ordre courant =====

    public bool HasOrder => _draft is not null;
    public bool NoOrder => _draft is null;
    public string Header => _draft is null ? "Aucun ordre sélectionné"
        : string.IsNullOrEmpty(_draft.Numero) ? "Nouvel ordre (non enregistré)" : _draft.Numero;
    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (SetProperty(ref _isDirty, value)) { OnPropertyChanged(nameof(DirtyText)); RaiseCommands(); }
        }
    }
    public string DirtyText => _isDirty ? "Modifications non enregistrées" : string.Empty;
    public string? RemoteChange { get => _remoteChange; private set { if (SetProperty(ref _remoteChange, value)) OnPropertyChanged(nameof(HasRemoteChange)); } }
    public bool HasRemoteChange => !string.IsNullOrEmpty(_remoteChange);

    private string Get(Func<MissionOrder, string> get) => _draft is null ? string.Empty : get(_draft);

    private void Set(Action<MissionOrder> set, string? property = null)
    {
        if (_draft is null) return;
        set(_draft);
        IsDirty = true;
        if (property is not null) OnPropertyChanged(property);
    }

    public string Titre { get => Get(o => o.Titre); set => Set(o => o.Titre = value); }
    public DateTime? DateOperation
    {
        get => DateTime.TryParse(_draft?.DateOperation, out var d) ? d : null;
        set => Set(o => o.DateOperation = value?.ToString("yyyy-MM-dd") ?? string.Empty);
    }
    public string Heure { get => Get(o => o.Heure); set => Set(o => o.Heure = value); }
    public IReadOnlyList<string> Statuts => OperaStatuts.All;
    public string Statut { get => Get(o => o.Statut); set { if (value is not null) Set(o => o.Statut = value); } }
    public string Commandement { get => Get(o => o.Commandement); set => Set(o => o.Commandement = value); }
    public string Unites { get => Get(o => o.Unites); set => Set(o => o.Unites = value); }
    public string Situation { get => Get(o => o.Situation); set => Set(o => o.Situation = value); }
    public string MissionText { get => Get(o => o.Mission); set => Set(o => o.Mission = value); }
    public string Execution { get => Get(o => o.Execution); set => Set(o => o.Execution = value); }
    public string Moyens { get => Get(o => o.Moyens); set => Set(o => o.Moyens = value); }
    public string Transmissions { get => Get(o => o.Transmissions); set => Set(o => o.Transmissions = value); }
    public IReadOnlyList<OperaMap> Maps => OperaMaps.All;
    public OperaMap? SelectedMap
    {
        get => _draft is null ? null : OperaMaps.Find(_draft.MapId);
        set
        {
            if (value is null || _draft is null || _draft.MapId == value.Id) return;
            if (_draft.Markers.Count + _draft.Lines.Count > 0)
                Info("Carte changée : les repères gardent leurs coordonnées, vérifie leur position.");
            Set(o => o.MapId = value.Id);
            _ = EnsureMapInfoAsync(value.Id);
            OnPropertyChanged(nameof(MapSourceText));
            Redraw?.Invoke();
        }
    }
    public string MetaText => _draft is null || string.IsNullOrEmpty(_draft.Id) ? string.Empty
        : $"Rédigé par {_draft.CreatedBy} · mis à jour le {_draft.UpdatedAt.ToLocalTime():dd/MM/yyyy à HH:mm} par {_draft.UpdatedBy}";

    // ===== Onglets =====

    public string Tab
    {
        get => _tab;
        set
        {
            if (!SetProperty(ref _tab, value)) return;
            foreach (var n in new[] { nameof(IsOrdreTab), nameof(IsCarteTab), nameof(IsDiffusionTab) }) OnPropertyChanged(n);
            if (value != "Carte") CancelDraft();
        }
    }
    public bool IsOrdreTab => _tab == "Ordre";
    public bool IsCarteTab => _tab == "Carte";
    public bool IsDiffusionTab => _tab == "Diffusion";

    // ===== Carte et suivi =====

    public MissionOrder? Order => _draft;
    public OperaMapInfo MapInfo
    {
        get
        {
            var map = OperaMaps.Find(_draft?.MapId);
            return _mapInfos.TryGetValue(map.Id, out var info) ? info : OperaMapInfo.Grid(map);
        }
    }
    public string MapSourceText
    {
        get
        {
            var map = OperaMaps.Find(_draft?.MapId);
            return Snapshot.MapsWithTiles.Contains(map.Id)
                ? $"{map.Name} · carte topographique copiée sur le serveur"
                : $"{map.Name} · quadrillage seul (carte non copiée sur le serveur)";
        }
    }

    private async Task EnsureMapInfoAsync(string? id)
    {
        var map = OperaMaps.Find(id);
        if (_mapInfos.ContainsKey(map.Id) || ArgosSession.Current is not { } session || !Snapshot.MapsWithTiles.Contains(map.Id)) return;
        try
        {
            var info = await session.Api.GetAsync<OperaMapInfo>($"api/opera/maps/{map.Id}");
            _mapInfos[map.Id] = info;
            OnPropertyChanged(nameof(MapInfo));
            Redraw?.Invoke();
        }
        catch
        {
            // Quadrillage seul.
        }
    }

    public IReadOnlyList<OperaTool> Tools { get; } =
    [
        new("select", "Sélection", "➚", "Clique un repère pour le modifier ; fais-le glisser pour le déplacer. Glisse le fond pour te déplacer, molette pour zoomer."),
        new(OperaKinds.Unite, "Unité", "▭", "Clique sur la carte pour placer une unité."),
        new(OperaKinds.Objectif, "Objectif", "◎", "Clique sur la carte pour placer un objectif."),
        new(OperaKinds.Point, "Point", "◆", "Clique sur la carte pour placer un point d'intérêt (PC, RV, point de passage…)."),
        new(OperaKinds.Annotation, "Note", "✎", "Clique sur la carte pour ajouter une annotation datée."),
        new(OperaKinds.Itineraire, "Itinéraire", "⤳", "Clique point par point, puis double-clique ou « Terminer le tracé »."),
        new(OperaKinds.Zone, "Zone", "⬠", "Clique les sommets de la zone, puis double-clique ou « Terminer le tracé ».")
    ];

    private void InitTools()
    {
        Tools[0].IsSelected = true;
        foreach (var t in Tools) t.Command = new RelayCommand(() => Tool = t.Id);
    }

    public string Tool
    {
        get => _tool;
        set
        {
            if (!SetProperty(ref _tool, value)) return;
            foreach (var t in Tools) t.IsSelected = t.Id == value;
            CancelDraft();
            OnPropertyChanged(nameof(ToolHelp));
            OnPropertyChanged(nameof(IsDrawingLine));
        }
    }
    public string ToolHelp => Tools.FirstOrDefault(t => t.Id == _tool)?.Help ?? string.Empty;
    public bool IsDrawingLine => _tool is OperaKinds.Itineraire or OperaKinds.Zone;
    public string? SelectedId => _selectedMarkerId;
    public IReadOnlyList<OperaPoint> DraftLine => _draftLine;

    public ObservableCollection<OperaMarkerRow> MarkerRows { get; } = [];
    public ObservableCollection<OperaHistoryRow> HistoryRows { get; } = [];
    public ObservableCollection<OperaHistoryRow> SendRows { get; } = [];
    public bool HasHistory => HistoryRows.Count > 0;
    public bool HasSends => SendRows.Count > 0;

    public string ProgressText => _draft is null || _draft.Objectifs == 0 ? "Aucun objectif placé"
        : $"{_draft.ObjectifsAtteints} objectif(s) atteint(s) sur {_draft.Objectifs}";
    public double Progress => (_draft?.Avancement ?? 0) * 100;
    public string UnitsSummary
    {
        get
        {
            var units = _draft?.Markers.Where(m => m.Kind == OperaKinds.Unite).ToList() ?? [];
            if (units.Count == 0) return "Aucune unité placée";
            return string.Join(" · ", OperaEtats.Unites.Select(s => (s, n: units.Count(u => u.Status == s))).Where(x => x.n > 0).Select(x => $"{x.n} {x.s.ToLowerInvariant()}"));
        }
    }

    private OperaMarker? SelectedMarker => _draft?.Markers.FirstOrDefault(m => m.Id == _selectedMarkerId);
    public bool HasSelectedMarker => SelectedMarker is not null;
    public bool NoSelectedMarker => SelectedMarker is null;
    public string MarkerLabel { get => SelectedMarker?.Label ?? string.Empty; set => EditMarker(m => m.Label = value); }
    public string MarkerNote { get => SelectedMarker?.Note ?? string.Empty; set => EditMarker(m => m.Note = value); }
    public string MarkerKind => SelectedMarker?.Kind ?? string.Empty;
    public string MarkerGrid => SelectedMarker is { } m ? "Grille " + OperaMaps.Grid(m.X, m.Y) : string.Empty;
    public IReadOnlyList<string> MarkerStatuses => SelectedMarker?.Kind == OperaKinds.Objectif ? OperaEtats.Objectifs : OperaEtats.Unites;
    public bool MarkerHasStatus => SelectedMarker?.Kind is OperaKinds.Unite or OperaKinds.Objectif;
    public string? MarkerStatus
    {
        get => SelectedMarker?.Status;
        set { if (value is not null && SelectedMarker?.Status != value) { EditMarker(m => m.Status = value); BuildMarkerRows(); NotifyProgress(); } }
    }

    private void EditMarker(Action<OperaMarker> edit)
    {
        if (SelectedMarker is not { } m || !CanEdit) return;
        edit(m);
        IsDirty = true;
        Redraw?.Invoke();
    }

    public void MapClick(double x, double y, bool doubleClick)
    {
        if (_draft is null || !CanEdit) return;
        switch (_tool)
        {
            case OperaKinds.Itineraire or OperaKinds.Zone:
                if (doubleClick) { FinishLine(); return; }
                _draftLine.Add(new OperaPoint(x, y));
                FinishLineCommand.RaiseCanExecuteChanged();
                Redraw?.Invoke();
                return;
            case OperaKinds.Unite or OperaKinds.Objectif or OperaKinds.Point or OperaKinds.Annotation:
                var count = _draft.Markers.Count(m => m.Kind == _tool) + 1;
                var marker = new OperaMarker
                {
                    Id = "n" + Guid.NewGuid().ToString("N")[..11],
                    Kind = _tool,
                    X = Math.Round(x), Y = Math.Round(y),
                    Label = _tool switch
                    {
                        OperaKinds.Unite => $"Unité {count}",
                        OperaKinds.Objectif => $"OBJ {(char)('A' + Math.Min(25, count - 1))}",
                        OperaKinds.Point => $"Point {count}",
                        _ => "Note"
                    },
                    Status = _tool == OperaKinds.Objectif ? OperaEtats.NonAtteint : OperaEtats.Prevu
                };
                _draft.Markers.Add(marker);
                IsDirty = true;
                _selectedMarkerId = marker.Id;
                Tool = "select";
                RefreshMap();
                return;
            default:
                Select(null);
                return;
        }
    }

    public void Select(string? id)
    {
        if (_selectedMarkerId == id) return;
        _selectedMarkerId = id;
        RefreshMarkerEditor();
        BuildMarkerRows();
        Redraw?.Invoke();
    }

    public void MoveMarker(string id, double x, double y, bool finished)
    {
        if (_draft?.Markers.FirstOrDefault(m => m.Id == id) is not { } m || !CanEdit) return;
        m.X = Math.Round(x);
        m.Y = Math.Round(y);
        IsDirty = true;
        if (finished) { OnPropertyChanged(nameof(MarkerGrid)); BuildMarkerRows(); }
        Redraw?.Invoke();
    }

    public void FinishLine()
    {
        if (_draft is null || _draftLine.Count < 2) { CancelDraft(); return; }
        var kind = _tool == OperaKinds.Zone ? OperaKinds.Zone : OperaKinds.Itineraire;
        var n = _draft.Lines.Count(l => l.Kind == kind) + 1;
        _draft.Lines.Add(new OperaLine
        {
            Id = "n" + Guid.NewGuid().ToString("N")[..11], Kind = kind, Label = kind == OperaKinds.Zone ? $"Zone {n}" : $"Itinéraire {n}",
            Points = [.. _draftLine.Select(p => new OperaPoint(Math.Round(p.X), Math.Round(p.Y)))]
        });
        _draftLine.Clear();
        IsDirty = true;
        FinishLineCommand.RaiseCanExecuteChanged();
        Redraw?.Invoke();
        Info($"{kind} tracé(e). Enregistre pour l'ajouter à l'ordre.");
    }

    public void CancelDraft()
    {
        if (_draftLine.Count == 0) return;
        _draftLine.Clear();
        FinishLineCommand.RaiseCanExecuteChanged();
        Redraw?.Invoke();
    }

    private void DeleteSelectedMarker()
    {
        if (_draft is null || SelectedMarker is not { } m) return;
        _draft.Markers.Remove(m);
        _selectedMarkerId = null;
        IsDirty = true;
        RefreshMap();
    }

    public ObservableCollection<OperaLineRow> LineRows { get; } = [];

    private void BuildMarkerRows()
    {
        MarkerRows.Clear();
        if (_draft is null) return;
        foreach (var m in _draft.Markers.OrderBy(m => OperaKinds.Markers.ToList().IndexOf(m.Kind)).ThenBy(m => m.Label, StringComparer.CurrentCulture))
            MarkerRows.Add(new OperaMarkerRow(m, m.Id == _selectedMarkerId, Select));
        LineRows.Clear();
        foreach (var l in _draft.Lines)
            LineRows.Add(new OperaLineRow(l, CanEdit ? new RelayCommand(() => { _draft.Lines.Remove(l); IsDirty = true; RefreshMap(); }) : null));
    }

    private void RefreshMarkerEditor()
    {
        foreach (var n in new[] { nameof(HasSelectedMarker), nameof(NoSelectedMarker), nameof(MarkerLabel), nameof(MarkerNote), nameof(MarkerKind),
                                  nameof(MarkerGrid), nameof(MarkerStatuses), nameof(MarkerHasStatus), nameof(MarkerStatus) })
            OnPropertyChanged(n);
        DeleteMarkerCommand.RaiseCanExecuteChanged();
    }

    private void NotifyProgress()
    {
        foreach (var n in new[] { nameof(ProgressText), nameof(Progress), nameof(UnitsSummary) }) OnPropertyChanged(n);
    }

    private void RefreshMap()
    {
        BuildMarkerRows();
        RefreshMarkerEditor();
        NotifyProgress();
        Redraw?.Invoke();
    }

    private void RefreshAll()
    {
        foreach (var n in new[] { nameof(HasOrder), nameof(NoOrder), nameof(Header), nameof(Titre), nameof(DateOperation), nameof(Heure), nameof(Statut),
                                  nameof(Commandement), nameof(Unites), nameof(Situation), nameof(MissionText), nameof(Execution), nameof(Moyens),
                                  nameof(Transmissions), nameof(SelectedMap), nameof(MetaText), nameof(MapInfo), nameof(MapSourceText) })
            OnPropertyChanged(n);
        HistoryRows.Clear();
        SendRows.Clear();
        if (_draft is not null)
        {
            foreach (var h in _draft.History.OrderByDescending(h => h.At).Take(200))
                HistoryRows.Add(new OperaHistoryRow(h.At.ToLocalTime().ToString("dd/MM HH:mm"), h.Text, h.By));
            foreach (var s in _draft.Sends.OrderByDescending(s => s.At))
                SendRows.Add(new OperaHistoryRow(s.At.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), $"{s.Mode} · {s.Recipients}", s.By));
        }
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(HasSends));
        RefreshMap();
        RaiseCommands();
    }

    private void RaiseCommands()
    {
        foreach (var c in new[] { NewCommand, SaveCommand, RevertCommand, DeleteCommand, DuplicateCommand, DeleteMarkerCommand, ExportCommand, DiscordCommand, MailCommand })
            c.RaiseCanExecuteChanged();
    }

    // ===== Diffusion =====

    public ObservableCollection<OperaRecipient> Recipients { get; } = [];
    public ObservableCollection<OperaRecipient> VisibleRecipients { get; } = [];
    public IEnumerable<OperaUnitChoice> RecipientUnits => Recipients.Select(r => r.Unite).Distinct().OrderBy(u => u, StringComparer.CurrentCulture)
        .Select(u => new OperaUnitChoice(u, new RelayCommand(() => CheckUnit(u)))).ToList();
    public string RecipientSearch { get => _recipientSearch; set { if (SetProperty(ref _recipientSearch, value)) FilterRecipients(); } }
    public string ExtraRecipients { get => _extraRecipients; set { if (SetProperty(ref _extraRecipients, value)) OnPropertyChanged(nameof(RecipientsSummary)); } }
    public string RecipientsSummary
    {
        get
        {
            var n = SelectedAddresses().Count;
            return n == 0 ? "Aucun destinataire sélectionné" : $"{n} destinataire(s) sélectionné(s)";
        }
    }
    public string DiscordText => DiscordEnabled
        ? "Publie le PDF de l'ordre dans le salon Discord des ordres de mission."
        : "Le salon Discord n'est pas configuré sur le serveur (Webhooks:Opera).";

    private void BuildRecipients()
    {
        var chosen = Recipients.Where(r => r.IsChecked).Select(r => r.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Recipients) r.PropertyChanged -= OnRecipientChanged;
        Recipients.Clear();
        var directory = ArgosSession.Current?.Mail.Snapshot.Directory ?? [];
        foreach (var e in directory.Where(e => !string.IsNullOrWhiteSpace(e.Address)).OrderBy(e => e.Unite).ThenBy(e => e.Name, StringComparer.CurrentCulture))
        {
            var r = new OperaRecipient(e) { IsChecked = chosen.Contains(e.Address) };
            r.PropertyChanged += OnRecipientChanged;
            Recipients.Add(r);
        }
        OnPropertyChanged(nameof(RecipientUnits));
        FilterRecipients();
    }

    private void OnRecipientChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(RecipientsSummary));

    private void FilterRecipients()
    {
        VisibleRecipients.Clear();
        var q = TextSearch.Normalize(_recipientSearch);
        foreach (var r in Recipients.Where(r => q.Length == 0 || TextSearch.Normalize($"{r.Name} {r.Address} {r.Unite}").Contains(q)))
            VisibleRecipients.Add(r);
        OnPropertyChanged(nameof(RecipientsSummary));
    }

    private void CheckUnit(string? unit)
    {
        if (unit is null) return;
        var targets = Recipients.Where(r => r.Unite == unit).ToList();
        var check = targets.Any(r => !r.IsChecked);
        foreach (var r in targets) r.IsChecked = check;
    }

    private List<string> SelectedAddresses()
        => Recipients.Where(r => r.IsChecked).Select(r => r.Address)
            .Concat(_extraRecipients.Split([';', ',', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // ===== Actions =====

    public string? Message { get => _message; private set { if (SetProperty(ref _message, value)) OnPropertyChanged(nameof(HasMessage)); } }
    public bool MessageIsError { get => _messageIsError; private set => SetProperty(ref _messageIsError, value); }
    public bool HasMessage => !string.IsNullOrEmpty(_message);
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) RaiseCommands(); } }

    private void Info(string text) { MessageIsError = false; Message = text; }
    private void Error(string text) { MessageIsError = true; Message = text; }

    public async Task<bool> SaveAsync()
    {
        if (_draft is null || ArgosSession.Current is not { } session) return false;
        CancelDraft();
        IsBusy = true;
        try
        {
            var result = await session.Api.SendAsync(HttpMethod.Post, "api/opera/orders", _draft);
            if (!result.Ok) { Error(result.Error ?? "Enregistrement refusé."); return false; }
            _selectedId = result.Id ?? _draft.Id;
            _draft.Id = _selectedId ?? string.Empty;
            IsDirty = false;
            await session.Opera.RefreshAsync();
            if (Snapshot.Orders.FirstOrDefault(o => o.Id == _selectedId) is { } saved) Load(saved);
            BuildOrders();
            Info($"{Header} enregistré.");
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task DeleteAsync()
    {
        if (_draft is null || string.IsNullOrEmpty(_draft.Id) || ArgosSession.Current is not { } session) return;
        IsBusy = true;
        try
        {
            var result = await session.Api.SendAsync(HttpMethod.Post, $"api/opera/orders/{_draft.Id}/delete");
            if (!result.Ok) { Error(result.Error ?? "Suppression refusée."); return; }
            Load(null);
            await session.Opera.RefreshAsync();
            Info("Ordre de mission supprimé.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>PDF de l'ordre tel qu'affiché (avec la carte quand la vue sait la dessiner).</summary>
    public async Task<byte[]?> BuildPdfAsync()
    {
        if (_draft is null) return null;
        PdfImage? image = null;
        if (RenderMap is not null)
        {
            try { image = await RenderMap(_draft, MapInfo); }
            catch { image = null; }
        }
        var by = ArgosSession.Current?.User.DisplayName ?? "CHIMERA";
        return await Task.Run(() => MissionOrderPdf.Build(_draft, image, by, DateTimeOffset.Now));
    }

    private string FileName => $"{(_draft?.Numero is { Length: > 0 } n ? n.Replace(' ', '_') : "Ordre")} - {string.Concat((_draft?.Titre ?? "").Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')).Trim()}.pdf";

    private async Task ExportAsync()
    {
        if (_draft is null) return;
        if (Storage is null) { Error("Enregistrement de fichiers indisponible sur ce poste."); return; }
        IsBusy = true;
        try
        {
            var pdf = await BuildPdfAsync();
            if (pdf is null) return;
            var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Exporter l'ordre de mission", SuggestedFileName = FileName, DefaultExtension = "pdf",
                FileTypeChoices = [new FilePickerFileType("Document PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }]
            });
            if (file is null) return;
            await using (var stream = await file.OpenWriteAsync())
                await stream.WriteAsync(pdf);
            Info($"PDF enregistré : {file.Name}");
            if (!string.IsNullOrEmpty(_draft.Id) && ArgosSession.Current is { } session)
                await session.Api.SendAsync(HttpMethod.Post, $"api/opera/orders/{_draft.Id}/send", new OperaSendRequest { LogOnly = true });
        }
        catch (Exception ex)
        {
            Error("Export impossible : " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SendAsync(string mode)
    {
        if (_draft is null || string.IsNullOrEmpty(_draft.Id) || ArgosSession.Current is not { } session) return;
        if (_isDirty && !await SaveAsync()) return;
        var recipients = SelectedAddresses();
        if (mode == "Courriel" && recipients.Count == 0)
        {
            Tab = "Diffusion";
            Error("Choisis au moins un destinataire dans l'onglet Diffusion.");
            return;
        }
        IsBusy = true;
        try
        {
            var pdf = await BuildPdfAsync();
            if (pdf is null) return;
            var result = await session.Api.SendAsync(HttpMethod.Post, $"api/opera/orders/{_draft.Id}/send",
                new OperaSendRequest { Mode = mode, Recipients = string.Join("; ", recipients), Pdf = Convert.ToBase64String(pdf) });
            if (!result.Ok) { Error(result.Error ?? "Envoi refusé."); return; }
            Info(mode == "Discord" ? "Ordre publié sur Discord." : $"Ordre envoyé par courriel à {recipients.Count} destinataire(s).");
            await session.Opera.RefreshAsync();
            if (mode == "Courriel") _ = session.Mail.RefreshAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public static string StatusColor(string status) => status switch
    {
        OperaEtats.EnCours => "#E07B00",
        OperaEtats.Atteint => "#2E7D32",
        OperaEtats.Bloque => "#B3261E",
        OperaEtats.NonAtteint => "#B3261E",
        _ => "#5B6B82"
    };

    public RelayCommand NewCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand RevertCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand ConfirmDeleteCommand { get; }
    public RelayCommand CancelDeleteCommand { get; }
    private bool _confirmDelete;
    public bool ConfirmDelete { get => _confirmDelete; set { if (SetProperty(ref _confirmDelete, value)) OnPropertyChanged(nameof(ConfirmDeleteText)); } }
    public string ConfirmDeleteText => _draft is null ? string.Empty : $"Supprimer définitivement {_draft.Numero} « {_draft.Titre} » ?";
    public RelayCommand TabCommand { get; }
    public RelayCommand ToolCommand { get; }
    public RelayCommand FilterCommand { get; }
    public RelayCommand DeleteMarkerCommand { get; }
    public RelayCommand FinishLineCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand DiscordCommand { get; }
    public RelayCommand MailCommand { get; }
    public RelayCommand CheckUnitCommand { get; }
    public RelayCommand ClearRecipientsCommand { get; }

    public void Dispose()
    {
        if (ArgosSession.Current is { } session)
        {
            session.Opera.Changed -= OnStoreChanged;
            session.Mail.Changed -= BuildRecipients;
        }
    }
}

public sealed class OperaLineRow(OperaLine line, RelayCommand? delete)
{
    public string Label => string.IsNullOrWhiteSpace(line.Label) ? line.Kind : line.Label;
    public string Kind => line.Kind;
    public string Detail => $"{line.Points.Count} points";
    public RelayCommand? DeleteCommand { get; } = delete;
    public bool CanDelete => delete is not null;
}
