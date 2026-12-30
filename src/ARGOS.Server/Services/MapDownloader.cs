using System.Text.Json;
using System.Text.Json.Nodes;
using Argos.Shared.Contracts;

namespace Argos.Server.Services;

/// <summary>
/// Copie des cartes ARMA 3 sur le serveur depuis un service GameMapStorage (par défaut atlas.plan-ops.fr).
/// Lancement sur le VPS : <c>ARGOS.Server.exe --cartes [altis,stratis,…] [--zoom-max 6] [--source https://…/]</c>.
/// Les tuiles déjà copiées sont gardées (reprise possible) ; une tuile à la fois, pour ménager le service source.
/// </summary>
public static class MapDownloader
{
    public static async Task<int> RunAsync(string[] args, string folder)
    {
        var source = new Uri(Arg(args, "--source") ?? "https://atlas.plan-ops.fr/");
        var game = Arg(args, "--jeu") ?? "arma3";
        var zoomMax = int.TryParse(Arg(args, "--zoom-max"), out var z) ? z : (int?)null;
        var list = Arg(args, "--cartes");
        var ids = string.IsNullOrWhiteSpace(list) || list.StartsWith("--", StringComparison.Ordinal)
            ? OperaMaps.All.Select(m => m.Id).ToList()
            : list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        using var http = new HttpClient { BaseAddress = source, Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("CHIMERA-Section-Chimera/1.0 (copie des cartes ARMA 3)");
        Console.WriteLine($"Copie des cartes {string.Join(", ", ids)} depuis {source} vers {folder}");
        var failures = 0;
        foreach (var id in ids)
        {
            try
            {
                await CopyMapAsync(http, source, game, id, Path.Combine(folder, id), zoomMax);
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"[{id}] copie impossible : {ex.Message}");
            }
        }
        Console.WriteLine(failures == 0 ? "Copie terminée." : $"Copie terminée avec {failures} carte(s) en erreur (relance la commande pour reprendre).");
        return failures == 0 ? 0 : 1;
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : i >= 0 ? string.Empty : null;
    }

    private static async Task CopyMapAsync(HttpClient http, Uri source, string game, string id, string target, int? zoomMax)
    {
        var json = await http.GetStringAsync($"api/v1/games/{Uri.EscapeDataString(game)}/maps/{Uri.EscapeDataString(id)}");
        var map = JsonNode.Parse(json) ?? throw new InvalidOperationException("réponse vide");
        var layers = map["layers"]?.AsArray() ?? throw new InvalidOperationException("aucun calque");
        // Calque topographique par défaut (sinon le premier calque topographique, sinon le premier).
        var layer = layers.FirstOrDefault(l => Str(l, "type") == "Topographic" && l?["isDefault"]?.GetValue<bool>() == true)
                    ?? layers.FirstOrDefault(l => Str(l, "type") == "Topographic")
                    ?? layers.FirstOrDefault()
                    ?? throw new InvalidOperationException("aucun calque");
        var pattern = Str(layer, "patternPng") ?? Str(layer, "pattern") ?? throw new InvalidOperationException("adresse des tuiles inconnue");
        if (pattern.StartsWith('/')) pattern = new Uri(source, pattern).ToString();
        var info = new OperaMapInfo
        {
            Id = id,
            Name = Str(map, "englishTitle") ?? id,
            SizeInMeters = Num(map, "sizeInMeters"),
            TileSize = (int)Num(layer, "tileSize", 256),
            FactorX = Num(layer, "factorX"),
            FactorY = Num(layer, "factorY"),
            MinZoom = (int)Num(layer, "minZoom"),
            MaxZoom = (int)Num(layer, "maxZoom"),
            Extension = pattern.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "webp" : "png",
            HasTiles = true
        };
        if (info.FactorX <= 0 || info.FactorY <= 0 || info.SizeInMeters <= 0) throw new InvalidOperationException("calque incomplet");
        if (zoomMax is { } cap) info.MaxZoom = Math.Max(info.MinZoom, Math.Min(info.MaxZoom, cap));

        Directory.CreateDirectory(target);
        var done = 0;
        var total = 0;
        for (var zoom = info.MinZoom; zoom <= info.MaxZoom; zoom++)
        {
            // Étendue de la carte en tuiles à ce zoom (voir OperaMapInfo).
            var scale = Math.Pow(2, zoom);
            var maxX = (int)Math.Floor(info.FactorX * info.SizeInMeters * scale / info.TileSize);
            var minY = (int)Math.Floor((info.TileSize - info.FactorY * info.SizeInMeters) * scale / info.TileSize);
            var maxY = (int)Math.Floor(info.TileSize * scale / info.TileSize) - 1;
            for (var x = 0; x <= maxX; x++)
            for (var y = Math.Max(0, minY); y <= maxY; y++)
            {
                total++;
                var file = Path.Combine(target, zoom.ToString(), x.ToString(), $"{y}.{info.Extension}");
                if (File.Exists(file)) { done++; continue; }
                var url = pattern.Replace("{z}", zoom.ToString()).Replace("{x}", x.ToString()).Replace("{y}", y.ToString());
                using var response = await http.GetAsync(url);
                if (!response.IsSuccessStatusCode) continue;           // tuile hors carte : ignorée
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllBytesAsync(file, await response.Content.ReadAsByteArrayAsync());
                done++;
                if (done % 200 == 0) Console.WriteLine($"[{id}] {done} tuiles copiées…");
            }
        }
        // L'index est écrit en dernier : la carte n'apparaît dans OPÉRA qu'une fois copiée.
        await File.WriteAllTextAsync(Path.Combine(target, "index.json"), JsonSerializer.Serialize(info, OperaMapStore.Json));
        Console.WriteLine($"[{id}] {info.Name} : {done} tuiles sur {total} (zoom {info.MinZoom} à {info.MaxZoom}).");
    }

    private static string? Str(JsonNode? node, string name) => node?[name]?.GetValueKind() == JsonValueKind.String ? node[name]!.GetValue<string>() : null;

    private static double Num(JsonNode? node, string name, double fallback = 0)
        => node?[name]?.GetValueKind() == JsonValueKind.Number ? node[name]!.GetValue<double>() : fallback;
}
