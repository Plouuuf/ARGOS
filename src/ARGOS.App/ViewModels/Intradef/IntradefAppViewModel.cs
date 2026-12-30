using System.Collections.ObjectModel;
using System.Text.Json;
using Argos.Services;
using Argos.Shared.Contracts;

namespace Argos.ViewModels.Intradef;

/// <summary>Un onglet du navigateur : son historique (précédent / suivant) et la page affichée.</summary>
public sealed class BrowserTab : ViewModelBase
{
    private readonly List<string> _history = [];
    private int _index = -1;
    private string _title = "Nouvel onglet";
    private bool _isSelected;

    public BrowserTab(IntradefAppViewModel owner)
    {
        SelectCommand = new RelayCommand(() => owner.SelectTab(this));
        CloseCommand = new RelayCommand(() => owner.CloseTab(this));
    }

    public string Address => _index >= 0 ? _history[_index] : IntradefAddress.Home;
    public string Title { get => _title; set => SetProperty(ref _title, value); }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
    public bool CanBack => _index > 0;
    public bool CanForward => _index < _history.Count - 1;
    public RelayCommand SelectCommand { get; }
    public RelayCommand CloseCommand { get; }

    public void Navigate(string address)
    {
        if (_index >= 0 && _history[_index] == address) return;
        if (_index < _history.Count - 1) _history.RemoveRange(_index + 1, _history.Count - _index - 1);
        _history.Add(address);
        _index = _history.Count - 1;
    }

    public void Back() { if (CanBack) _index--; }
    public void Forward() { if (CanForward) _index++; }
}

/// <summary>Ligne du plan du site, des favoris ou de l'historique.</summary>
public sealed record IntradefLink(string Address, string Title, string Detail, bool Locked, RelayCommand OpenCommand)
{
    public string Display => IntradefAddress.Display(Address);
    public bool HasDetail => Detail.Length > 0;
}

/// <summary>Une case à cocher de rôle dans le panneau d'édition d'une page.</summary>
public sealed class IntradefRoleChoice(string name, bool isChecked) : ViewModelBase
{
    private bool _isChecked = isChecked;
    public string Name { get; } = name;
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}

/// <summary>
/// Navigateur simulé « Intradef » : onglets, barre d'adresse, précédent / suivant, accueil, favoris et historique
/// (enregistrés sur le poste), pages réservées par rôle, et édition des pages par les administrateurs.
/// </summary>
public sealed class IntradefAppViewModel : ViewModelBase, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly DesktopViewModel _desktop;
    private BrowserTab? _current;
    private string _addressText = string.Empty;
    private IntradefPage? _page;
    private IntradefLockedPage? _locked;
    private bool _notFound;
    private bool _isEditing;
    private string? _message;
    private bool _messageIsError;
    private string _sidePanel = "Plan";
    private LocalData _local = new();

    // Édition
    private string? _editId;
    private string _editTitle = string.Empty;
    private string _editAddress = string.Empty;
    private string _editContent = string.Empty;
    private bool _editPublished = true;

    public IntradefAppViewModel(DesktopViewModel desktop)
    {
        _desktop = desktop;
        GoCommand = new RelayCommand(() => Navigate(AddressText));
        BackCommand = new RelayCommand(() => { _current?.Back(); Show(); }, () => _current?.CanBack == true);
        ForwardCommand = new RelayCommand(() => { _current?.Forward(); Show(); }, () => _current?.CanForward == true);
        RefreshCommand = new RelayCommand(() => _ = Store?.RefreshAsync());
        HomeCommand = new RelayCommand(() => Navigate(IntradefAddress.Home));
        NewTabCommand = new RelayCommand(() => AddTab(IntradefAddress.Home));
        FavoriteCommand = new RelayCommand(ToggleFavorite);
        ClearHistoryCommand = new RelayCommand(() => { _local.History.Clear(); SaveLocal(); BuildLists(); });
        SidePanelCommand = new RelayCommand(p => SidePanel = p as string ?? "Plan");
        EditCommand = new RelayCommand(() => StartEdit(_page), () => CanEdit && _page is not null);
        NewPageCommand = new RelayCommand(() => StartEdit(null), () => CanEdit);
        SaveCommand = new RelayCommand(() => _ = SaveAsync(), () => CanEdit);
        DeleteCommand = new RelayCommand(() => _ = DeleteAsync(), () => CanEdit && _editId is not null);
        CancelEditCommand = new RelayCommand(() => IsEditing = false);
        LinkCommand = new RelayCommand(p => { if (p is string a) Navigate(a); });

        LoadLocal();
        if (ArgosSession.Current is { } session)
        {
            session.Intradef.Changed += Show;
            if (!session.Intradef.IsLoaded) _ = session.Intradef.RefreshAsync();
        }
        AddTab(IntradefAddress.Home);
    }

    private RemoteStore<IntradefSnapshot>? Store => ArgosSession.Current?.Intradef;
    private IntradefSnapshot Snapshot => Store?.Snapshot ?? new IntradefSnapshot();

    public ObservableCollection<BrowserTab> Tabs { get; } = [];
    public ObservableCollection<IntradefLink> SiteMap { get; } = [];
    public ObservableCollection<IntradefLink> Favorites { get; } = [];
    public ObservableCollection<IntradefLink> History { get; } = [];
    public ObservableCollection<IntradefRoleChoice> EditRoles { get; } = [];

    public string AddressText { get => _addressText; set => SetProperty(ref _addressText, value); }
    public IntradefPage? Page { get => _page; private set => SetProperty(ref _page, value); }
    public List<IntradefMarkup.Block> Blocks => IntradefMarkup.Parse(_page?.Content);
    public bool HasPage => _page is not null;
    public bool IsLocked => _locked is not null;
    public bool IsNotFound => _notFound;
    public string LockedText => _locked is null ? string.Empty
        : $"La page « {_locked.Title} » est réservée aux personnels ayant l'un de ces rôles : {string.Join(", ", _locked.Roles)}.";
    public string NotFoundText => $"Aucune page n'existe à l'adresse {IntradefAddress.Display(_current?.Address ?? string.Empty)}.";
    public string PageInfo => _page is null ? string.Empty
        : $"Mise à jour le {_page.UpdatedAt.ToLocalTime():dd/MM/yyyy à HH:mm} par {_page.UpdatedBy}"
          + (_page.Roles.Count > 0 ? $" · Réservée : {string.Join(", ", _page.Roles)}" : string.Empty)
          + (_page.Published ? string.Empty : " · NON PUBLIÉE");
    public bool IsFavorite => _local.Favorites.Any(f => f.Address == _current?.Address);
    public string FavoriteGlyph => IsFavorite ? "★" : "☆";
    public bool CanEdit => Snapshot.CanEdit;
    public string? LoadError => Store?.LastError;
    public bool HasLoadError => !string.IsNullOrEmpty(LoadError);

    public string SidePanel
    {
        get => _sidePanel;
        set
        {
            if (!SetProperty(ref _sidePanel, value)) return;
            foreach (var n in new[] { nameof(IsPlan), nameof(IsFavoris), nameof(IsHistorique) }) OnPropertyChanged(n);
        }
    }
    public bool IsPlan => _sidePanel == "Plan";
    public bool IsFavoris => _sidePanel == "Favoris";
    public bool IsHistorique => _sidePanel == "Historique";

    public bool IsEditing { get => _isEditing; set { if (SetProperty(ref _isEditing, value)) OnPropertyChanged(nameof(IsReading)); } }
    public bool IsReading => !_isEditing;
    public string EditTitle { get => _editTitle; set => SetProperty(ref _editTitle, value); }
    public string EditAddress { get => _editAddress; set => SetProperty(ref _editAddress, value); }
    public string EditContent { get => _editContent; set => SetProperty(ref _editContent, value); }
    public bool EditPublished { get => _editPublished; set => SetProperty(ref _editPublished, value); }
    public string EditHeader => _editId is null ? "Nouvelle page" : "Modifier la page";
    public string? Message { get => _message; private set { if (SetProperty(ref _message, value)) OnPropertyChanged(nameof(HasMessage)); } }
    public bool MessageIsError { get => _messageIsError; private set => SetProperty(ref _messageIsError, value); }
    public bool HasMessage => !string.IsNullOrEmpty(_message);

    public RelayCommand GoCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand ForwardCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand HomeCommand { get; }
    public RelayCommand NewTabCommand { get; }
    public RelayCommand FavoriteCommand { get; }
    public RelayCommand ClearHistoryCommand { get; }
    public RelayCommand SidePanelCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand NewPageCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand CancelEditCommand { get; }
    public RelayCommand LinkCommand { get; }

    // ===== Onglets et navigation =====

    public void AddTab(string address)
    {
        var tab = new BrowserTab(this);
        tab.Navigate(IntradefAddress.Normalize(address));
        Tabs.Add(tab);
        SelectTab(tab);
    }

    public void SelectTab(BrowserTab tab)
    {
        _current = tab;
        foreach (var t in Tabs) t.IsSelected = ReferenceEquals(t, tab);
        IsEditing = false;
        Show();
    }

    public void CloseTab(BrowserTab tab)
    {
        var index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);
        if (Tabs.Count == 0) { AddTab(IntradefAddress.Home); return; }
        if (ReferenceEquals(tab, _current)) SelectTab(Tabs[Math.Clamp(index, 0, Tabs.Count - 1)]);
    }

    public void Navigate(string? raw)
    {
        if (_current is null) return;
        IsEditing = false;
        Message = null;
        _current.Navigate(IntradefAddress.Normalize(raw));
        Show();
    }

    private void Show()
    {
        var address = _current?.Address ?? IntradefAddress.Home;
        var snapshot = Snapshot;
        var page = snapshot.Pages.FirstOrDefault(p => p.Address == address);
        _locked = page is null ? snapshot.Locked.FirstOrDefault(p => p.Address == address) : null;
        _notFound = page is null && _locked is null && Store?.IsLoaded == true;
        Page = page;
        AddressText = IntradefAddress.Display(address);
        if (_current is not null)
            _current.Title = page?.Title ?? _locked?.Title ?? (_notFound ? "Page introuvable" : "Chargement…");
        if (page is not null) RecordHistory(page);
        foreach (var n in new[] { nameof(Blocks), nameof(HasPage), nameof(IsLocked), nameof(IsNotFound), nameof(LockedText), nameof(NotFoundText),
                                  nameof(PageInfo), nameof(IsFavorite), nameof(FavoriteGlyph), nameof(CanEdit), nameof(LoadError), nameof(HasLoadError) })
            OnPropertyChanged(n);
        foreach (var c in new[] { BackCommand, ForwardCommand, EditCommand, NewPageCommand, SaveCommand, DeleteCommand }) c.RaiseCanExecuteChanged();
        BuildLists();
    }

    private void BuildLists()
    {
        var snapshot = Snapshot;
        SiteMap.Clear();
        foreach (var p in snapshot.Pages.OrderBy(p => p.Address != IntradefAddress.Home).ThenBy(p => p.Title, StringComparer.CurrentCulture))
            SiteMap.Add(Link(p.Address, p.Title, p.Roles.Count > 0 ? "Réservée" : string.Empty, false));
        foreach (var p in snapshot.Locked.OrderBy(p => p.Title, StringComparer.CurrentCulture))
            SiteMap.Add(Link(p.Address, p.Title, "Accès refusé", true));
        Favorites.Clear();
        foreach (var f in _local.Favorites) Favorites.Add(Link(f.Address, f.Title, string.Empty, false));
        History.Clear();
        foreach (var h in _local.History.Take(50)) History.Add(Link(h.Address, h.Title, h.At.ToLocalTime().ToString("dd/MM HH:mm"), false));
    }

    private IntradefLink Link(string address, string title, string detail, bool locked)
        => new(address, title, detail, locked, new RelayCommand(() => Navigate(address)));

    // ===== Favoris et historique (sur ce poste) =====

    private void ToggleFavorite()
    {
        if (_current is null) return;
        var address = _current.Address;
        if (_local.Favorites.RemoveAll(f => f.Address == address) == 0)
            _local.Favorites.Add(new LocalEntry { Address = address, Title = _current.Title, At = DateTimeOffset.Now });
        SaveLocal();
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteGlyph));
        BuildLists();
    }

    private void RecordHistory(IntradefPage page)
    {
        if (_local.History.FirstOrDefault() is { } last && last.Address == page.Address) return;
        _local.History.Insert(0, new LocalEntry { Address = page.Address, Title = page.Title, At = DateTimeOffset.Now });
        if (_local.History.Count > 200) _local.History.RemoveRange(200, _local.History.Count - 200);
        SaveLocal();
    }

    private string LocalPath => Path.Combine(AppPaths.DataDirectory,
        $"intradef-{string.Concat((ArgosSession.Current?.User.UserId ?? "anonyme").Where(char.IsLetterOrDigit))}.json");

    private void LoadLocal()
    {
        try
        {
            if (File.Exists(LocalPath)) _local = JsonSerializer.Deserialize<LocalData>(File.ReadAllText(LocalPath), Json) ?? new LocalData();
        }
        catch
        {
            _local = new LocalData();
        }
    }

    private void SaveLocal()
    {
        try { File.WriteAllText(LocalPath, JsonSerializer.Serialize(_local, Json)); }
        catch { /* favoris non enregistrés : sans gravité */ }
    }

    // ===== Édition (administrateurs) =====

    private void StartEdit(IntradefPage? page)
    {
        _editId = page?.Id;
        EditTitle = page?.Title ?? string.Empty;
        EditAddress = page?.Address ?? string.Empty;
        EditContent = page?.Content ?? "# Titre de la page\n\nTexte de la page.";
        EditPublished = page?.Published ?? true;
        EditRoles.Clear();
        foreach (var role in ChimeraRoles.All.Concat(page?.Roles ?? []).Distinct())
            EditRoles.Add(new IntradefRoleChoice(role, page?.Roles.Contains(role) == true));
        Message = null;
        OnPropertyChanged(nameof(EditHeader));
        DeleteCommand.RaiseCanExecuteChanged();
        IsEditing = true;
    }

    private async Task SaveAsync()
    {
        var session = ArgosSession.Current;
        if (session is null) return;
        var page = new IntradefPage
        {
            Id = _editId ?? string.Empty, Title = EditTitle, Address = string.IsNullOrWhiteSpace(EditAddress) ? EditTitle : EditAddress,
            Content = EditContent, Published = EditPublished, Roles = EditRoles.Where(r => r.IsChecked).Select(r => r.Name).ToList()
        };
        var result = await session.Api.SendAsync(HttpMethod.Post, "api/intradef/pages", page);
        MessageIsError = !result.Ok;
        Message = result.Ok ? "Page enregistrée." : result.Error ?? "Enregistrement refusé.";
        if (!result.Ok) return;
        IsEditing = false;
        await session.Intradef.RefreshAsync();
        Navigate(IntradefAddress.Normalize(page.Address));
    }

    private async Task DeleteAsync()
    {
        var session = ArgosSession.Current;
        if (session is null || _editId is null) return;
        var result = await session.Api.SendAsync(HttpMethod.Post, $"api/intradef/pages/{_editId}/delete");
        MessageIsError = !result.Ok;
        Message = result.Ok ? "Page supprimée." : result.Error ?? "Suppression refusée.";
        if (!result.Ok) return;
        IsEditing = false;
        await session.Intradef.RefreshAsync();
        Navigate(IntradefAddress.Home);
    }

    public void Dispose()
    {
        if (ArgosSession.Current is { } session) session.Intradef.Changed -= Show;
    }

    private sealed class LocalData
    {
        public List<LocalEntry> Favorites { get; set; } = [];
        public List<LocalEntry> History { get; set; } = [];
    }

    private sealed class LocalEntry
    {
        public string Address { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
