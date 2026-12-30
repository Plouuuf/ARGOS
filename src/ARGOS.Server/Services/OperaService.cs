using Argos.Shared.Contracts;
using static Argos.Server.Services.OdeDatabase;

namespace Argos.Server.Services;

/// <summary>
/// OPÉRA : ordres de mission, plan de la zone d'opérations et suivi de l'avancement.
/// Lecture pour tous les utilisateurs de CHIMERA ; rédaction et mise à jour de la carte avec le rôle Discord
/// d'OPÉRA (AppRoles:ordres), ou pour l'encadrement et les administrateurs. Envoi en PDF sur Discord (webhook) ou par courriel (OUTLOOK).
/// </summary>
public sealed class OperaService(OdeDatabase db, RealtimeHub hub, OperaMapStore maps, MailService mail, DiscordWebhookService webhooks)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static bool CanEdit(ArgosUserDto user)
        => AccessLevels.CanUse(user.Levels, ArgosApps.Ordres) || user.Levels.Contains(AccessLevels.Administration)
           || user.Levels.Contains(AccessLevels.Encadrement) || user.Levels.Contains(AccessLevels.Developpeur);

    public OperaSnapshot Snapshot(ArgosUserDto user) => new()
    {
        Orders = db.Docs<MissionOrder>(RemiseTables.OperaOrders)
            .OrderByDescending(o => o.DateOperation).ThenByDescending(o => o.CreatedAt).ToList(),
        CanEdit = CanEdit(user),
        MapsWithTiles = maps.Available(),
        DiscordEnabled = webhooks.OperaEnabled,
        ServerTime = DateTimeOffset.UtcNow
    };

    public MissionOrder? Get(string id) => db.GetDoc<MissionOrder>(RemiseTables.OperaOrders, id);

    /// <summary>Création ou mise à jour d'un ordre (texte, carte, statuts) ; chaque changement de carte est daté dans l'historique.</summary>
    public async Task<OdeResult> SaveAsync(ArgosUserDto user, MissionOrder incoming)
    {
        if (!CanEdit(user)) return new OdeResult(false, "Ton rôle Discord ne permet pas de rédiger des ordres de mission dans OPÉRA.");
        if (string.IsNullOrWhiteSpace(incoming.Titre)) return new OdeResult(false, "Donne un titre à l'ordre de mission.");

        await _gate.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var existing = string.IsNullOrWhiteSpace(incoming.Id) ? null : Get(incoming.Id);
            var order = incoming;
            order.Id = existing?.Id ?? Guid.NewGuid().ToString("N");
            order.Numero = existing?.Numero is { Length: > 0 } numero ? numero
                : $"OM {now.ToLocalTime().Year}-{db.NextCounter("opera-" + now.ToLocalTime().Year):000}";
            order.Titre = order.Titre.Trim();
            if (!OperaStatuts.All.Contains(order.Statut)) order.Statut = OperaStatuts.Prevu;
            order.MapId = OperaMaps.Find(order.MapId).Id;
            order.CreatedAt = existing?.CreatedAt ?? now;
            order.CreatedBy = existing?.CreatedBy is { Length: > 0 } by ? by : user.DisplayName;
            order.UpdatedAt = now;
            order.UpdatedBy = user.DisplayName;
            order.Sends = existing?.Sends ?? [];

            // Historique de la carte : tenu par le serveur, jamais réécrit par le poste.
            var history = existing?.History ?? [];
            foreach (var text in MapChanges(existing, order))
                history.Add(new OperaHistoryEntry { At = now, By = user.DisplayName, Text = text });
            if (existing is null) history.Add(new OperaHistoryEntry { At = now, By = user.DisplayName, Text = "Ordre de mission créé." });
            else if (existing.Statut != order.Statut) history.Add(new OperaHistoryEntry { At = now, By = user.DisplayName, Text = $"Opération : {order.Statut}." });
            order.History = history.TakeLast(500).ToList();
            foreach (var m in order.Markers.Where(m => string.IsNullOrWhiteSpace(m.Id))) m.Id = Guid.NewGuid().ToString("N")[..12];
            foreach (var l in order.Lines.Where(l => string.IsNullOrWhiteSpace(l.Id))) l.Id = Guid.NewGuid().ToString("N")[..12];
            foreach (var m in order.Markers)
            {
                var before = existing?.Markers.FirstOrDefault(x => x.Id == m.Id);
                if (before is null || before.X != m.X || before.Y != m.Y || before.Status != m.Status || before.Label != m.Label)
                {
                    m.At = now;
                    m.By = user.DisplayName;
                }
            }

            db.SaveDoc(RemiseTables.OperaOrders, order.Id, now, order);
            db.AddJournal(new JournalEntry
            {
                At = now, UserId = user.UserId, UserName = user.DisplayName,
                Action = existing is null ? "Ordre de mission créé" : "Ordre de mission modifié", Target = order.Numero, Details = order.Titre
            });
            await NotifyAsync();
            return new OdeResult(true, null, order.Id);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Lignes d'historique : unités déplacées, statuts, objectifs atteints, annotations.</summary>
    public static List<string> MapChanges(MissionOrder? before, MissionOrder after)
    {
        var lines = new List<string>();
        var old = (before?.Markers ?? []).ToDictionary(m => m.Id);
        foreach (var m in after.Markers)
        {
            var name = string.IsNullOrWhiteSpace(m.Label) ? m.Kind : m.Label;
            if (string.IsNullOrWhiteSpace(m.Id) || !old.TryGetValue(m.Id, out var o))
            {
                lines.Add(m.Kind == OperaKinds.Annotation
                    ? $"Annotation en {OperaMaps.Grid(m.X, m.Y)} : {name}"
                    : $"{m.Kind} « {name} » placé(e) en {OperaMaps.Grid(m.X, m.Y)}.");
                continue;
            }
            if (o.Status != m.Status)
                lines.Add(m.Kind == OperaKinds.Objectif ? $"Objectif « {name} » : {m.Status.ToLowerInvariant()}." : $"{name} : {m.Status}.");
            if (Math.Abs(o.X - m.X) > 1 || Math.Abs(o.Y - m.Y) > 1)
                lines.Add($"{name} déplacé(e) en {OperaMaps.Grid(m.X, m.Y)}.");
        }
        foreach (var gone in old.Values.Where(o => after.Markers.All(m => m.Id != o.Id)))
            lines.Add($"{(string.IsNullOrWhiteSpace(gone.Label) ? gone.Kind : gone.Label)} retiré(e) de la carte.");
        var oldLines = (before?.Lines ?? []).Select(l => l.Id).ToHashSet();
        foreach (var l in after.Lines.Where(l => string.IsNullOrWhiteSpace(l.Id) || !oldLines.Contains(l.Id)))
            lines.Add($"{l.Kind} « {(string.IsNullOrWhiteSpace(l.Label) ? l.Kind : l.Label)} » tracé(e).");
        if (before is not null && before.MapId != after.MapId)
            lines.Add($"Carte : {OperaMaps.Find(after.MapId).Name}.");
        return lines;
    }

    public async Task<OdeResult> DeleteAsync(ArgosUserDto user, string id)
    {
        if (!CanEdit(user)) return new OdeResult(false, "Ton rôle Discord ne permet pas de supprimer des ordres de mission.");
        if (Get(id) is not { } order) return new OdeResult(false, "Ordre de mission introuvable.");
        db.DeleteDoc(RemiseTables.OperaOrders, id);
        db.AddJournal(new JournalEntry
        {
            At = DateTimeOffset.UtcNow, UserId = user.UserId, UserName = user.DisplayName, Action = "Ordre de mission supprimé",
            Target = order.Numero, Details = order.Titre
        });
        await NotifyAsync();
        return new OdeResult(true);
    }

    /// <summary>Envoi de l'ordre en PDF : sur Discord, par courriel, ou simple trace d'un export enregistré sur le poste.</summary>
    public async Task<OdeResult> SendAsync(ArgosUserDto user, string id, OperaSendRequest request)
    {
        if (Get(id) is not { } order) return new OdeResult(false, "Ordre de mission introuvable.");
        var fileName = $"{order.Numero.Replace(' ', '_')} - {string.Concat(order.Titre.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_'))}.pdf".Trim();
        string recipients;
        if (request.LogOnly)
        {
            recipients = "Enregistré sur le poste";
            request.Mode = "PDF";
        }
        else
        {
            byte[] pdf;
            try { pdf = Convert.FromBase64String(request.Pdf ?? string.Empty); }
            catch (FormatException) { return new OdeResult(false, "PDF illisible."); }
            if (pdf.Length < 5 || pdf.Length > 15 * 1024 * 1024) return new OdeResult(false, "PDF vide ou trop lourd (15 Mo au plus).");

            if (request.Mode == "Discord")
            {
                if (!CanEdit(user)) return new OdeResult(false, "Ton rôle Discord ne permet pas de diffuser les ordres de mission.");
                if (!webhooks.OperaEnabled) return new OdeResult(false, "Le salon Discord d'OPÉRA n'est pas configuré sur le serveur (Webhooks:Opera).");
                var sent = await webhooks.SendOperaAsync($"{order.Numero} — {order.Titre}", Summary(order),
                    [("Date", Date(order)), ("Statut", order.Statut), ("Carte", OperaMaps.Find(order.MapId).Name), ("Diffusé par", user.DisplayName)],
                    pdf, fileName, "application/pdf");
                if (!sent) return new OdeResult(false, "Envoi sur Discord impossible (salon ou webhook invalide).");
                recipients = "Salon Discord OPÉRA";
            }
            else
            {
                request.Mode = "Courriel";
                var result = await mail.SendAsync(user, new MailDraftRequest
                {
                    To = request.Recipients,
                    Subject = $"[DIFFUSION RESTREINTE] {order.Numero} — {order.Titre}",
                    Body = $"Ordre de mission {order.Numero} — {order.Titre}\n{Date(order)}\n\n{Summary(order)}\n\nL'ordre complet est en pièce jointe (PDF).",
                    Importance = MailImportance.Haute,
                    NewAttachments = [new MailNewAttachment { Name = fileName, ContentType = "application/pdf", Data = request.Pdf! }]
                });
                if (!result.Ok) return new OdeResult(false, result.Error ?? "Envoi du courriel impossible.");
                recipients = request.Recipients;
            }
        }

        await _gate.WaitAsync();
        try
        {
            if (Get(id) is { } fresh)
            {
                fresh.Sends.Add(new OperaSend { At = DateTimeOffset.UtcNow, By = user.DisplayName, Mode = request.Mode, Recipients = recipients });
                db.SaveDoc(RemiseTables.OperaOrders, fresh.Id, DateTimeOffset.UtcNow, fresh);
            }
        }
        finally
        {
            _gate.Release();
        }
        await NotifyAsync();
        return new OdeResult(true);
    }

    private static string Date(MissionOrder o)
        => string.IsNullOrWhiteSpace(o.DateOperation) ? "Date à définir"
            : DateTime.TryParse(o.DateOperation, out var d) ? $"{d:dd/MM/yyyy}{(string.IsNullOrWhiteSpace(o.Heure) ? "" : " à " + o.Heure)}" : o.DateOperation;

    private static string Summary(MissionOrder o)
    {
        var mission = string.IsNullOrWhiteSpace(o.Mission) ? o.Situation : o.Mission;
        mission = mission.Replace("**", "").Trim();
        return mission.Length <= 600 ? mission : mission[..600] + "…";
    }

    private Task NotifyAsync() => hub.BroadcastAsync(new RealtimeMessage(RealtimeTypes.OperaChanged));
}
