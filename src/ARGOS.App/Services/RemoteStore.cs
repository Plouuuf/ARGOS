using Avalonia.Threading;

namespace Argos.Services;

/// <summary>
/// État d'une application partagé par les fenêtres du poste, rechargé à l'ouverture puis à chaque signal du serveur.
/// <see cref="Changed"/> est toujours levé sur le fil de l'interface.
/// </summary>
public class RemoteStore<T>(ApiClient api, string path, string appName) where T : class, new()
{
    private readonly object _sync = new();
    private Task? _running;
    private bool _pending;

    public T Snapshot { get; private set; } = new();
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
                Snapshot = await api.GetAsync<T>(path);
                IsLoaded = true;
                LastError = null;
            }
            catch (Exception ex)
            {
                LastError = ex switch
                {
                    UnauthorizedAccessException => ex.Message,
                    InvalidOperationException when ex.Message.Contains("(404)") =>
                        $"Le serveur CHIMERA n'est pas à jour : {appName} n'y est pas installé (mettre à jour le serveur).",
                    InvalidOperationException => "Erreur du serveur CHIMERA : " + ex.Message,
                    HttpRequestException or TaskCanceledException => "Serveur CHIMERA injoignable.",
                    _ => "Réponse illisible du serveur CHIMERA : " + ex.Message
                };
            }
            Dispatcher.UIThread.Post(() => Changed?.Invoke());
            lock (_sync)
            {
                if (!_pending) return;
                _pending = false;
            }
        }
    }

    /// <summary>Remplace l'état sans passer par le serveur (captures d'écran de test).</summary>
    public void Apply(T snapshot)
    {
        Snapshot = snapshot;
        IsLoaded = true;
        LastError = null;
        Changed?.Invoke();
    }
}
