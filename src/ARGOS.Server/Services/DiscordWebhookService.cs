using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Argos.Server.Services;

/// <summary>Salons Discord alimentés par CHIMERA (adresses de webhook, dans appsettings.Local.json).</summary>
public sealed class WebhookOptions
{
    /// <summary>Webhook du salon qui reçoit les ordres de mission d'OPÉRA (Discord › salon › Intégrations › Webhooks).</summary>
    public string Opera { get; set; } = string.Empty;
}

/// <summary>Publication d'un document (PDF, image) dans un salon Discord, avec un résumé.</summary>
public sealed class DiscordWebhookService(IOptionsMonitor<WebhookOptions> options, ILogger<DiscordWebhookService> logger)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public bool OperaEnabled => IsWebhook(options.CurrentValue.Opera);

    public static bool IsWebhook(string? url)
        => !string.IsNullOrWhiteSpace(url)
           && Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && uri.Scheme == Uri.UriSchemeHttps
           && (uri.Host.EndsWith("discord.com", StringComparison.OrdinalIgnoreCase)
               || uri.Host.EndsWith("discordapp.com", StringComparison.OrdinalIgnoreCase))
           && uri.AbsolutePath.Contains("/api/webhooks/", StringComparison.Ordinal);

    /// <summary>Envoie un ordre de mission sur le salon OPÉRA ; renvoie false (sans lever d'erreur) si l'envoi échoue.</summary>
    public Task<bool> SendOperaAsync(string title, string description, IEnumerable<(string Name, string Value)> fields,
        byte[] file, string fileName, string contentType)
        => SendAsync(options.CurrentValue.Opera, title, description, fields, file, fileName, contentType);

    private async Task<bool> SendAsync(string url, string title, string description, IEnumerable<(string Name, string Value)> fields,
        byte[] file, string fileName, string contentType)
    {
        if (!IsWebhook(url)) return false;
        try
        {
            var embed = new Dictionary<string, object>
            {
                ["title"] = Trim(title, 250),
                ["description"] = Trim(description, 3500),
                ["color"] = 0x0B2A66,
                ["fields"] = fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Take(20)
                    .Select(f => new Dictionary<string, object> { ["name"] = Trim(f.Name, 250), ["value"] = Trim(f.Value, 1000), ["inline"] = true })
                    .ToArray(),
                ["footer"] = new Dictionary<string, object> { ["text"] = "CHIMERA · OPÉRA · DIFFUSION RESTREINTE" },
                ["timestamp"] = DateTimeOffset.UtcNow.ToString("O")
            };
            var payload = new Dictionary<string, object> { ["username"] = "CHIMERA", ["embeds"] = new[] { embed } };
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(JsonSerializer.Serialize(payload), System.Text.Encoding.UTF8, "application/json"), "payload_json");
            var content = new ByteArrayContent(file);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            form.Add(content, "files[0]", fileName);
            using var response = await Http.PostAsync(url, form);
            if (response.IsSuccessStatusCode) return true;
            logger.LogWarning("Webhook Discord : réponse {Status}", (int)response.StatusCode);
            return false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Webhook Discord : envoi impossible");
            return false;
        }
    }

    private static string Trim(string? value, int max)
    {
        var v = string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();
        return v.Length <= max ? v : v[..(max - 1)] + "…";
    }
}
