using System.Text.Json;
using Argos.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Argos.Server.Services;

/// <summary>Dossier des cartes ARMA 3 copiées sur le serveur (Maps:Folder, sinon « cartes » à côté de la base).</summary>
public sealed class MapsOptions
{
    public string Folder { get; set; } = string.Empty;
}

/// <summary>
/// Cartes ARMA 3 copiées sur le serveur, au format des tuiles GameMapStorage :
/// {dossier}/{carte}/index.json (calque) et {dossier}/{carte}/{z}/{x}/{y}.png.
/// </summary>
public sealed class OperaMapStore(IOptionsMonitor<MapsOptions> options)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string Folder
    {
        get
        {
            var folder = options.CurrentValue.Folder;
            if (string.IsNullOrWhiteSpace(folder)) folder = Path.Combine(AppContext.BaseDirectory, "data", "cartes");
            return Path.GetFullPath(folder);
        }
    }

    private static bool SafeId(string id) => id.Length is > 0 and < 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public OperaMapInfo Info(string id)
    {
        var map = OperaMaps.Find(id);
        var path = Path.Combine(Folder, map.Id, "index.json");
        if (SafeId(map.Id) && File.Exists(path))
        {
            try
            {
                if (JsonSerializer.Deserialize<OperaMapInfo>(File.ReadAllText(path), Json) is { } info)
                {
                    info.Id = map.Id;
                    info.Name = map.Name;
                    info.HasTiles = true;
                    return info;
                }
            }
            catch (JsonException)
            {
                // Fichier abîmé : quadrillage seul.
            }
        }
        return OperaMapInfo.Grid(map);
    }

    public List<string> Available() => OperaMaps.All.Where(m => File.Exists(Path.Combine(Folder, m.Id, "index.json"))).Select(m => m.Id).ToList();

    /// <summary>Chemin d'une tuile, ou null si elle n'existe pas (hors carte, zoom non copié).</summary>
    public string? Tile(string id, int z, int x, int y)
    {
        if (!SafeId(id) || z is < 0 or > 12 || x < 0 || y < 0) return null;
        var info = Info(id);
        if (!info.HasTiles) return null;
        var path = Path.Combine(Folder, id, z.ToString(), x.ToString(), $"{y}.{info.Extension}");
        return File.Exists(path) ? path : null;
    }
}
