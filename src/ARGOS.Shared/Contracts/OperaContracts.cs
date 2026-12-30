namespace Argos.Shared.Contracts;

// =====================================================================
// OPÉRA : ordres de mission de la Section Chimera, plan de la zone d'opérations (cartes ARMA 3)
// et suivi de l'avancement. Rédaction réservée au rôle OPÉRA ; lecture pour tous les utilisateurs de CHIMERA.
// =====================================================================

public static class OperaStatuts
{
    public const string Prevu = "Prévu";
    public const string EnCours = "En cours";
    public const string Termine = "Terminé";
    public static readonly IReadOnlyList<string> All = [Prevu, EnCours, Termine];
}

/// <summary>Statut d'une unité ou d'un objectif sur la carte.</summary>
public static class OperaEtats
{
    public const string Prevu = "Prévu";
    public const string EnCours = "En cours";
    public const string Atteint = "Atteint";
    public const string Bloque = "Bloqué";
    public const string NonAtteint = "Non atteint";
    public static readonly IReadOnlyList<string> Unites = [Prevu, EnCours, Atteint, Bloque];
    public static readonly IReadOnlyList<string> Objectifs = [NonAtteint, Atteint];
}

public static class OperaKinds
{
    public const string Unite = "Unité";
    public const string Objectif = "Objectif";
    public const string Point = "Point d'intérêt";
    public const string Annotation = "Annotation";
    public const string Itineraire = "Itinéraire";
    public const string Zone = "Zone";
    public static readonly IReadOnlyList<string> Markers = [Unite, Objectif, Point, Annotation];
    public static readonly IReadOnlyList<string> Lines = [Itineraire, Zone];
}

/// <summary>Carte ARMA 3 : identifiant (nom du monde), nom affiché et taille du terrain en mètres.</summary>
public sealed record OperaMap(string Id, string Name, double WorldSize);

public static class OperaMaps
{
    public static readonly IReadOnlyList<OperaMap> All =
    [
        new("altis", "Altis", 30720),
        new("stratis", "Stratis", 8192),
        new("tanoa", "Tanoa", 15360),
        new("malden", "Malden", 12800),
        new("enoch", "Livonia", 12800),
        new("vr", "Terrain virtuel (VR)", 8192)
    ];

    public static OperaMap Find(string? id) => All.FirstOrDefault(m => m.Id == id) ?? All[0];

    /// <summary>Coordonnées de grille ARMA (mètres) : « 123 456 » (100 m) pour x = 12 345, y = 45 678.</summary>
    public static string Grid(double x, double y) => $"{(int)Math.Floor(Math.Max(0, x) / 100):000} {(int)Math.Floor(Math.Max(0, y) / 100):000}";
}

public sealed record OperaPoint(double X, double Y);

public sealed class OperaMarker
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = OperaKinds.Unite;
    public string Label { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }
    public string Status { get; set; } = OperaEtats.Prevu;
    public string Note { get; set; } = string.Empty;
    public DateTimeOffset At { get; set; }
    public string By { get; set; } = string.Empty;
}

public sealed class OperaLine
{
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = OperaKinds.Itineraire;
    public string Label { get; set; } = string.Empty;
    public List<OperaPoint> Points { get; set; } = [];
}

public sealed class OperaHistoryEntry
{
    public DateTimeOffset At { get; set; }
    public string By { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
}

public sealed class OperaSend
{
    public DateTimeOffset At { get; set; }
    public string By { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;          // PDF, Discord, Courriel
    public string Recipients { get; set; } = string.Empty;
}

public sealed class MissionOrder
{
    public string Id { get; set; } = string.Empty;
    public string Numero { get; set; } = string.Empty;        // « OM 2026-004 », attribué à la création
    public string Titre { get; set; } = string.Empty;
    public string DateOperation { get; set; } = string.Empty; // yyyy-MM-dd
    public string Heure { get; set; } = string.Empty;         // « 20:30 »
    public string Statut { get; set; } = OperaStatuts.Prevu;
    public string Commandement { get; set; } = string.Empty;
    public string Unites { get; set; } = string.Empty;
    public string Situation { get; set; } = string.Empty;
    public string Mission { get; set; } = string.Empty;
    public string Execution { get; set; } = string.Empty;
    public string Moyens { get; set; } = string.Empty;
    public string Transmissions { get; set; } = string.Empty;
    public string MapId { get; set; } = OperaMaps.All[0].Id;
    public List<OperaMarker> Markers { get; set; } = [];
    public List<OperaLine> Lines { get; set; } = [];
    public List<OperaHistoryEntry> History { get; set; } = [];
    public List<OperaSend> Sends { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;

    public int Objectifs => Markers.Count(m => m.Kind == OperaKinds.Objectif);
    public int ObjectifsAtteints => Markers.Count(m => m.Kind == OperaKinds.Objectif && m.Status == OperaEtats.Atteint);
    /// <summary>Avancement : objectifs atteints sur objectifs (0 à 1).</summary>
    public double Avancement => Objectifs == 0 ? 0 : (double)ObjectifsAtteints / Objectifs;
}

public sealed class OperaSnapshot
{
    public List<MissionOrder> Orders { get; set; } = [];
    public bool CanEdit { get; set; }
    /// <summary>Cartes dont les tuiles sont copiées sur le serveur (les autres s'affichent en quadrillage).</summary>
    public List<string> MapsWithTiles { get; set; } = [];
    public bool DiscordEnabled { get; set; }
    public DateTimeOffset ServerTime { get; set; }
}

/// <summary>Envoi d'un ordre : sur Discord ou par courriel (PDF en base 64, produit par le poste).</summary>
public sealed class OperaSendRequest
{
    public string Mode { get; set; } = "Discord";
    public string Recipients { get; set; } = string.Empty;     // adresses séparées par « ; » (courriel)
    public string Pdf { get; set; } = string.Empty;
    /// <summary>Export PDF enregistré sur le poste : seulement tracé dans l'historique des envois.</summary>
    public bool LogOnly { get; set; }
}

/// <summary>
/// Calque de tuiles d'une carte copiée sur le serveur (format GameMapStorage) :
/// pixel au zoom z = ((FactorX × x), (TileSize − FactorY × y)) × 2^z, x vers l'est et y vers le nord en mètres.
/// </summary>
public sealed class OperaMapInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public double SizeInMeters { get; set; }
    public int TileSize { get; set; } = 256;
    public double FactorX { get; set; }
    public double FactorY { get; set; }
    public int MinZoom { get; set; }
    public int MaxZoom { get; set; }
    public string Extension { get; set; } = "png";
    public bool HasTiles { get; set; }

    /// <summary>Carte sans tuiles : quadrillage seul, à la taille du terrain.</summary>
    public static OperaMapInfo Grid(OperaMap map) => new()
    {
        Id = map.Id, Name = map.Name, SizeInMeters = map.WorldSize, TileSize = 256,
        FactorX = 256 / map.WorldSize, FactorY = 256 / map.WorldSize, MinZoom = 0, MaxZoom = 6
    };
}
