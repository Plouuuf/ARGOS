using Argos.Shared.Contracts;
using Avalonia.Threading;

namespace Argos.Services;

/// <summary>
/// État ILIAS partagé par les fenêtres du poste.
/// Rechargé à l'ouverture puis à chaque signal « ilias-changed » du serveur.
/// <see cref="Changed"/> est toujours levé sur le fil de l'interface.
/// </summary>
public sealed class IliasStore(ApiClient api)
{
    private readonly object _sync = new();
    private Task? _running;
    private bool _pending;

    public IliasSnapshot Snapshot { get; private set; } = new();
    public bool IsLoaded { get; private set; }
    public string? LastError { get; private set; }

    public event Action? Changed;

    public Task RefreshAsync()
    {
        lock (_sync)
        {
            if (_running is { IsCompleted: false })
            {
                _pending = true;
                return _running;
            }
            _pending = false;
            _running = RunAsync();
            return _running;
        }
    }

    private async Task RunAsync()
    {
        while (true)
        {
            try
            {
                Snapshot = await api.GetAsync<IliasSnapshot>("api/ilias/state");
                IsLoaded = true;
                LastError = null;
            }
            catch (Exception ex)
            {
                LastError = ex switch
                {
                    UnauthorizedAccessException => ex.Message,
                    InvalidOperationException when ex.Message.Contains("(404)") =>
                        "Le serveur CHIMERA n'est pas à jour : EUREKA n'y est pas installé (mettre à jour le serveur du VPS).",
                    InvalidOperationException => "Erreur du serveur CHIMERA : " + ex.Message,
                    HttpRequestException or TaskCanceledException => "Serveur CHIMERA injoignable.",
                    _ => "Réponse illisible du serveur CHIMERA : " + ex.Message
                };
            }
            Dispatcher.UIThread.Post(() => Changed?.Invoke());

            lock (_sync)
            {
                if (!_pending)
                    return;
                _pending = false;
            }
        }
    }

    /// <summary>Remplace l'état sans passer par le serveur (captures d'écran de test).</summary>
    public void Apply(IliasSnapshot snapshot)
    {
        Snapshot = snapshot;
        IsLoaded = true;
        LastError = null;
        Changed?.Invoke();
    }

    public IliasDocument? FindDocument(string? id) => Snapshot.Documents.FirstOrDefault(d => d.Id == id);
    public IliasFormation? FindFormation(string? id) => Snapshot.Formations.FirstOrDefault(f => f.Id == id);
    public IliasQuiz? FindQuiz(string? id) => Snapshot.Quizzes.FirstOrDefault(q => q.Id == id);
    public IliasCategory? FindCategory(string? id) => Snapshot.Categories.FirstOrDefault(c => c.Id == id);
}
