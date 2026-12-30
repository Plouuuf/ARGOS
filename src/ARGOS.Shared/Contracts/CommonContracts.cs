namespace Argos.Shared.Contracts;

/// <summary>Ligne du journal d'activité (non modifiable).</summary>
public sealed class JournalEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime LocalAt => At.ToLocalTime().DateTime;

    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
}

public sealed record TextRequest(string Text);

/// <summary>Valeurs de <see cref="OdeResult.Id"/> renvoyées par un envoi sur Discord.</summary>
public static class PrintDiscord
{
    public const string Sent = "discord:envoye";
    public const string Disabled = "discord:inactif";
    public const string Failed = "discord:echec";
}

/// <summary>Résultat d'une action : ok, ou message d'erreur lisible (et identifiant créé).</summary>
public sealed record OdeResult(bool Ok, string? Error = null, string? Id = null);
