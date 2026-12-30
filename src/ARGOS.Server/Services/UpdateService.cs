using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Argos.Shared.Contracts;

namespace Argos.Server.Services;

public sealed class UpdateOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>Dépôt GitHub dont les « Releases » contiennent les compilations (build-N).</summary>
    public string Repository { get; set; } = "Plouuuf/ARGOS";
    /// <summary>Jeton GitHub en lecture (obligatoire seulement si le dépôt est privé).</summary>
    public string GitHubToken { get; set; } = string.Empty;
    public int CheckMinutes { get; set; } = 10;
    /// <summary>Le serveur s'installe lui-même (Windows) quand une nouvelle compilation est publiée.</summary>
    public bool AutoInstallServer { get; set; } = true;
}

/// <summary>
/// Mise à jour automatique : lit la dernière Release GitHub, garde les paquets des postes (servis par /api/update)
/// et, sur le VPS Windows, installe la nouvelle version du serveur puis le redémarre (retour arrière si elle ne démarre pas).
/// </summary>
public sealed class UpdateService(IConfiguration configuration, RealtimeHub hub, ILogger<UpdateService> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static string Dir { get; set; } = Path.Combine(AppContext.BaseDirectory, "data", "updates");
    private string CurrentFile => Path.Combine(Dir, "current.json");
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private UpdateOptions Options => configuration.GetSection("Update").Get<UpdateOptions>() ?? new UpdateOptions();

    /// <summary>Paquets disponibles pour les postes.</summary>
    public UpdateInfo Current()
    {
        try
        {
            if (File.Exists(CurrentFile) && JsonSerializer.Deserialize<UpdateInfo>(File.ReadAllText(CurrentFile), Json) is { } info)
            {
                info.ServerBuild = BuildInfo.Number;
                return info;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Fichier de mise à jour illisible.");
        }
        return new UpdateInfo { ServerBuild = BuildInfo.Number, Version = BuildInfo.Version };
    }

    public string? PackagePath(string platform)
    {
        var info = Current();
        var name = platform switch { "windows" => UpdatePackages.Windows, "macos" => UpdatePackages.MacOs, _ => null };
        if (name is null || info.Build == 0) return null;
        var path = Path.Combine(Dir, UpdatePackages.TagPrefix + info.Build, name);
        return File.Exists(path) ? path : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken); }
        catch (OperationCanceledException) { return; }
        // Linux : le serveur tient depuis 45 s, la version installée est bonne (voir demarrage.sh).
        if (OperatingSystem.IsLinux())
            try { File.Delete(Path.Combine(Dir, "demarrages")); } catch { /* absent */ }

        while (!stoppingToken.IsCancellationRequested)
        {
            var options = Options;
            if (options.Enabled)
            {
                try
                {
                    // Garde-fou : une vérification bloquée ne doit jamais empêcher les suivantes.
                    await CheckAsync(options, stoppingToken).WaitAsync(TimeSpan.FromMinutes(15), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Trace("ERREUR : " + ex);
                }
            }
            try { await Task.Delay(TimeSpan.FromMinutes(Math.Max(2, options.CheckMinutes)), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private HttpRequestMessage Request(UpdateOptions options, string url, bool binary)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ARGOS-Server", BuildInfo.Version));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(binary ? "application/octet-stream" : "application/vnd.github+json"));
        if (!string.IsNullOrWhiteSpace(options.GitHubToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.GitHubToken.Trim());
        return request;
    }

    private async Task CheckAsync(UpdateOptions options, CancellationToken ct)
    {
        using var response = await _http.SendAsync(Request(options, $"https://api.github.com/repos/{options.Repository}/releases/latest", false), ct);
        if (!response.IsSuccessStatusCode)
        {
            Trace($"GitHub a répondu {(int)response.StatusCode} sur releases/latest ({options.Repository})" +
                  (string.IsNullOrWhiteSpace(options.GitHubToken) ? " (dépôt privé ? renseigner Update:GitHubToken)." : "."));
            return;
        }
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
        if (!tag.StartsWith(UpdatePackages.TagPrefix, StringComparison.Ordinal) || !int.TryParse(tag[UpdatePackages.TagPrefix.Length..], out var build))
            return;
        var assets = root.GetProperty("assets").EnumerateArray()
            .ToDictionary(a => a.GetProperty("name").GetString() ?? string.Empty, a => a.GetProperty("url").GetString() ?? string.Empty);
        var version = root.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
        var published = root.TryGetProperty("published_at", out var p) && p.TryGetDateTimeOffset(out var at) ? at : DateTimeOffset.UtcNow;

        // Paquets des postes, servis par le serveur (les postes n'ont pas besoin d'accéder à GitHub).
        var current = Current();
        if (build > current.Build)
        {
            var folder = Path.Combine(Dir, UpdatePackages.TagPrefix + build);
            Directory.CreateDirectory(folder);
            var info = new UpdateInfo { Build = build, Version = version, PublishedAt = published };
            foreach (var (name, setter) in new (string, Action<UpdateInfo>)[]
                     {
                         (UpdatePackages.Windows, i => i.Windows = true),
                         (UpdatePackages.MacOs, i => i.MacOs = true)
                     })
            {
                if (!assets.TryGetValue(name, out var url)) continue;
                await DownloadAsync(options, url, Path.Combine(folder, name), ct);
                setter(info);
            }
            File.WriteAllText(CurrentFile, JsonSerializer.Serialize(info, Json));
            foreach (var old in Directory.GetDirectories(Dir, UpdatePackages.TagPrefix + "*"))
                if (!string.Equals(Path.GetFileName(old), UpdatePackages.TagPrefix + build, StringComparison.Ordinal))
                    try { Directory.Delete(old, true); } catch { /* fichier en cours d'envoi : supprimé la prochaine fois */ }
            Trace($"Postes : {version} (build {build}) disponible.");
        }

        Trace($"Dernière version : {tag} ; serveur en service : build {BuildInfo.Number} ; postes : build {Current().Build} ; " +
              $"auto-installation {(options.AutoInstallServer ? "activée" : "désactivée")}, système : {(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : "autre")}, " +
              $"paquet serveur : {assets.ContainsKey(ServerPackage)}, déjà tentée : {AlreadyTried(build)}.");

        // Le serveur lui-même (VPS Windows ou Linux, compilation officielle uniquement).
        if (options.AutoInstallServer && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && BuildInfo.Number > 0 && build > BuildInfo.Number
            && assets.TryGetValue(ServerPackage, out var serverUrl) && !AlreadyTried(build))
        {
            var zip = Path.Combine(Dir, $"serveur-{build}.zip");
            await DownloadAsync(options, serverUrl, zip, ct);
            File.WriteAllText(Path.Combine(Dir, "tentative.txt"), build.ToString());
            Trace($"Paquet serveur build {build} téléchargé : lancement de l'installation (dossier {AppContext.BaseDirectory}).");
            foreach (var old in Directory.GetFiles(Dir, "serveur-*.zip").Where(f => !f.EndsWith($"serveur-{build}.zip", StringComparison.Ordinal)))
                try { File.Delete(old); } catch { /* anciens paquets */ }
            // Rien ne doit pouvoir bloquer avant le lancement du script : ni la journalisation Windows
            // (c'est là que les builds 43 à 65 restaient figées), ni l'annonce aux postes.
            try
            {
                if (OperatingSystem.IsLinux())
                {
                    await AnnounceRestartAsync();
                    InstallServerLinux(zip);      // ne revient pas : le service redémarre sur la nouvelle version
                    return;
                }
                InstallServer(zip);
                Trace("Script d'installation lancé.");
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await hub.BroadcastAsync(new RealtimeMessage(RealtimeTypes.Notify, Title: "Mise à jour de CHIMERA",
                            Text: "Le serveur redémarre pour se mettre à jour : reconnexion automatique dans quelques secondes."));
                    }
                    catch
                    {
                        // Annonce facultative.
                    }
                });
            }
            catch (Exception ex)
            {
                Trace("Lancement de l'installation impossible : " + ex);
                File.Delete(Path.Combine(Dir, "tentative.txt"));   // nouvel essai à la prochaine vérification
                throw;
            }
        }
    }

    private static string ServerPackage => OperatingSystem.IsLinux() ? UpdatePackages.ServerLinux : UpdatePackages.Server;

    private async Task AnnounceRestartAsync()
    {
        try
        {
            await hub.BroadcastAsync(new RealtimeMessage(RealtimeTypes.Notify, Title: "Mise à jour de CHIMERA",
                Text: "Le serveur redémarre pour se mettre à jour : reconnexion automatique dans quelques secondes.")).WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(1500);
        }
        catch
        {
            // Annonce facultative.
        }
    }

    /// <summary>
    /// Linux (service systemd « chimera », Restart=always) : les nouveaux fichiers remplacent les anciens par renommage
    /// (possible même pour l'exécutable en cours), les anciens sont gardés dans data/updates/precedente,
    /// puis le serveur s'arrête et systemd le relance sur la nouvelle version. Si elle ne tient pas,
    /// demarrage.sh remet la précédente après trois démarrages ratés. Jamais touchés : data/ et appsettings.Local.json.
    /// </summary>
    private void InstallServerLinux(string zip)
    {
        var root = AppContext.BaseDirectory;
        var fresh = Path.Combine(Dir, "nouvelle");
        var backup = Path.Combine(Dir, "precedente");
        if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, fresh);
        if (!File.Exists(Path.Combine(fresh, "ARGOS.Server"))) throw new InvalidOperationException("Paquet Linux invalide (ARGOS.Server absent).");
        File.Delete(Path.Combine(fresh, "appsettings.Local.json"));
        if (Directory.Exists(backup)) Directory.Delete(backup, true);
        foreach (var source in Directory.GetFiles(fresh, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(fresh, source);
            if (relative.StartsWith("data" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            var target = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target))
            {
                var saved = Path.Combine(backup, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                File.Copy(target, saved, true);
            }
            var temp = target + ".maj";
            File.Copy(source, temp, true);
            File.Move(temp, target, true);
        }
        foreach (var exe in new[] { "ARGOS.Server", "demarrage.sh", "installer-chimera.sh" })
        {
            var path = Path.Combine(root, exe);
            if (File.Exists(path))
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                           UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        Directory.Delete(fresh, true);
        File.Delete(zip);
        Trace("Nouvelle version copiée (Linux) : redémarrage par systemd.");
        Environment.Exit(0);
    }

    /// <summary>Journal des vérifications (data\updates\verification.log) pour diagnostiquer la mise à jour du VPS.</summary>
    private static void Trace(string text)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var file = Path.Combine(Dir, "verification.log");
            if (File.Exists(file) && new FileInfo(file).Length > 300_000) File.Delete(file);
            if (!File.Exists(file)) File.WriteAllText(file, string.Empty, new System.Text.UTF8Encoding(true));
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
            // Journal facultatif.
        }
    }

    private bool AlreadyTried(int build)
    {
        var file = Path.Combine(Dir, "tentative.txt");
        return File.Exists(file) && File.ReadAllText(file).Trim() == build.ToString();
    }

    private async Task DownloadAsync(UpdateOptions options, string url, string target, CancellationToken ct)
    {
        using var response = await _http.SendAsync(Request(options, url, true), HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var temp = target + ".part";
        await using (var file = File.Create(temp))
            await response.Content.CopyToAsync(file, ct);
        File.Move(temp, target, true);
    }

    /// <summary>
    /// Script lancé par une tâche planifiée distincte (SYSTEM) : il survit à l'arrêt du serveur,
    /// remplace les fichiers (jamais data\ ni appsettings.Local.json), redémarre, et revient en arrière si besoin.
    /// </summary>
    private void InstallServer(string zip)
    {
        var root = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var script = Path.Combine(Dir, "maj-serveur.ps1");
        var log = Path.Combine(Dir, "maj-serveur.log");
        File.WriteAllText(script, $$"""
            $ErrorActionPreference = "Continue"
            Start-Transcript -Path '{{log}}' -Append | Out-Null
            $Root = '{{root}}'
            $Zip = '{{zip}}'
            $Task = 'ARGOS Server'
            $Exe = Join-Path $Root 'ARGOS.Server.exe'
            $Tmp = Join-Path $env:TEMP 'argos-maj'
            Start-Sleep -Seconds 3
            Remove-Item $Tmp -Recurse -Force -ErrorAction SilentlyContinue
            Expand-Archive -Path $Zip -DestinationPath $Tmp -Force
            if (-not (Test-Path (Join-Path $Tmp 'ARGOS.Server.exe'))) { Write-Output 'Paquet invalide.'; Stop-Transcript; exit 1 }
            Remove-Item (Join-Path $Tmp 'appsettings.Local.json') -Force -ErrorAction SilentlyContinue
            Stop-ScheduledTask -TaskName $Task -ErrorAction SilentlyContinue
            Get-Process -Name 'ARGOS.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
            for ($i = 0; $i -lt 30 -and (Get-Process -Name 'ARGOS.Server' -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Seconds 1 }
            Copy-Item $Exe (Join-Path $Root 'ARGOS.Server.old.exe') -Force
            Copy-Item -Path (Join-Path $Tmp '*') -Destination $Root -Recurse -Force
            Start-ScheduledTask -TaskName $Task
            Start-Sleep -Seconds 20
            if (-not (Get-Process -Name 'ARGOS.Server' -ErrorAction SilentlyContinue)) {
                Write-Output 'La nouvelle version ne démarre pas : retour à la précédente.'
                Stop-ScheduledTask -TaskName $Task -ErrorAction SilentlyContinue
                Copy-Item (Join-Path $Root 'ARGOS.Server.old.exe') $Exe -Force
                Start-ScheduledTask -TaskName $Task
            } else { Write-Output 'Mise à jour installée.' }
            Remove-Item $Tmp -Recurse -Force -ErrorAction SilentlyContinue
            Remove-Item $Zip -Force -ErrorAction SilentlyContinue
            Stop-Transcript | Out-Null
            """, new UTF8Encoding(true));

        const string task = "CHIMERA Mise a jour";
        Run("schtasks", $"/Create /TN \"{task}\" /SC ONCE /ST 00:00 /SD 01/01/2030 /RU SYSTEM /RL HIGHEST /F " +
                        $"/TR \"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \\\"{script}\\\"\"");
        if (!Run("schtasks", $"/Run /TN \"{task}\""))
        {
            // Planificateur indisponible : script lancé directement, détaché du serveur.
            Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"")
            {
                UseShellExecute = true,
                CreateNoWindow = true
            });
            Trace("Script lancé directement (sans tâche planifiée).");
        }
    }

    private bool Run(string file, string args)
    {
        using var process = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
        process?.WaitForExit(30_000);
        if (process is { ExitCode: not 0 })
        {
            var error = process.StandardError.ReadToEnd();
            Trace($"{file} {args} a échoué (code {process.ExitCode}) : {error.Trim()}");
        }
        else Trace($"{file} {args.Split(' ').FirstOrDefault()} : OK");
        return process is { HasExited: true, ExitCode: 0 };
    }

    public override void Dispose()
    {
        _http.Dispose();
        base.Dispose();
    }
}
