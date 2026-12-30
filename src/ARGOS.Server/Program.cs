using System.Security.Cryptography;
using System.Text;
using Argos.Server.Services;
using Argos.Shared.Contracts;

namespace Argos.Server;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            // Copie des cartes ARMA 3 pour OPÉRA (ligne de commande sur le VPS, serveur arrêté ou non).
            if (args.Contains("--cartes"))
            {
                var config = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true).AddJsonFile("appsettings.Local.json", optional: true).Build();
                var store = new OperaMapStore(new StaticOptions<MapsOptions>(config.GetSection("Maps").Get<MapsOptions>() ?? new MapsOptions()));
                return await MapDownloader.RunAsync(args, store.Folder);
            }
            await RunServerAsync(args);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static async Task RunServerAsync(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });

        // Secrets locaux (non versionnés) : appsettings.Local.json à côté de l'exécutable.
        builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

        builder.Services.Configure<ArgosServerOptions>(builder.Configuration.GetSection("ARGOS"));
        builder.Services.Configure<DiscordOAuthOptions>(builder.Configuration.GetSection("Discord"));
        builder.Services.AddSingleton<AuthSessionStore>();
        builder.Services.AddSingleton<PersistentDiscordSessionStore>();
        builder.Services.AddSingleton<ProfileService>();
        builder.Services.AddSingleton<DiscordOAuthService>();
        builder.Services.AddSingleton<RealtimeHub>();
        // Notifications par message privé Discord (bot ARGOS) quand le joueur n'a pas ARGOS ouvert.
        builder.Services.AddSingleton<NotificationPreferencesService>();
        builder.Services.AddSingleton<IDiscordDirectMessenger, DiscordBotMessenger>();
        builder.Services.AddSingleton(sp => new DiscordNotifier(
            sp.GetRequiredService<NotificationPreferencesService>(),
            sp.GetRequiredService<IDiscordDirectMessenger>(),
            sp.GetRequiredService<RealtimeHub>().IsDiscordUserConnected,
            sp.GetRequiredService<ILogger<DiscordNotifier>>()));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<DiscordNotifier>());
        builder.Services.AddSingleton(_ => new OdeDatabase());
        builder.Services.AddSingleton<SigtaoService>();
        builder.Services.AddSingleton<IliasService>();
        builder.Services.AddSingleton<IntradefService>();
        builder.Services.Configure<MapsOptions>(builder.Configuration.GetSection("Maps"));
        builder.Services.AddSingleton<OperaMapStore>();
        builder.Services.AddSingleton<OperaService>();
        builder.Services.AddSingleton<MailService>();
        builder.Services.AddSingleton<FilesService>();
        builder.Services.AddSingleton<PrinterService>();
        builder.Services.AddSingleton<UpdateService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateService>());
        builder.Services.Configure<WebhookOptions>(builder.Configuration.GetSection("Webhooks"));
        builder.Services.AddSingleton<DiscordWebhookService>();

        var app = builder.Build();

        // CONCERTO : à chaque connexion, les rôles Discord configurés sont reportés dans le dossier du joueur.
        {
            var oauth = app.Services.GetRequiredService<DiscordOAuthService>();
            var concerto = app.Services.GetRequiredService<SigtaoService>();
            var oauthOptions = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<DiscordOAuthOptions>>();
            oauth.MemberRolesRead += (discordId, roles) =>
                _ = concerto.SyncDiscordRolesAsync(discordId, roles, oauthOptions.CurrentValue.ConcertoRoles);
        }

        var accessKey = app.Configuration["ARGOS:AccessKey"];
        if (string.IsNullOrWhiteSpace(accessKey) || accessKey.StartsWith("CHANGE_ME", StringComparison.Ordinal))
            throw new InvalidOperationException("La clé du serveur (ARGOS:AccessKey) doit être configurée avant le démarrage.");

        if (!app.Services.GetRequiredService<DiscordOAuthService>().IsConfigured)
            app.Logger.LogWarning("Connexion Discord non configurée : renseigner Discord:ClientId, ClientSecret, PublicBaseUrl, GuildId et RequiredRoleId.");

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });

        app.MapGet("/", () => Results.Ok(new { service = "CHIMERA Server", status = "online" }));
        app.MapGet("/health", (RealtimeHub hub) => Results.Ok(new
        {
            status = "ok",
            version = typeof(Program).Assembly.GetName().Version?.ToString(3),
            build = BuildInfo.Number,
            applications = new[] { "adagio-ode", "adagio-remise", "mco", "sigtao", "efibi", "ilias", "mail" },
            utc = DateTimeOffset.UtcNow,
            connections = hub.ConnectionCount
        }));

        // ===== Mise à jour des postes (sans connexion : l'écran de verrouillage se met à jour seul) =====

        app.MapGet("/api/update", (UpdateService updates) => Results.Ok(updates.Current()));
        app.MapGet("/api/update/{platform}", (string platform, UpdateService updates) =>
            updates.PackagePath(platform) is { } path ? Results.File(path, "application/zip", $"ARGOS-{platform}.zip") : Results.NotFound());

        // ===== Connexion Discord =====

        app.MapPost("/auth/discord/session", (DiscordOAuthService oauth, AuthSessionStore sessions) =>
        {
            if (!oauth.IsConfigured)
                return Results.Problem("La connexion Discord n'est pas configurée sur le serveur CHIMERA.", statusCode: 503);
            var session = sessions.CreateSession();
            return Results.Ok(new AuthSessionStartResponse(session.Id, oauth.BuildAuthorizeUrl(session.Id), session.ExpiresAt));
        });

        app.MapGet("/auth/discord/status/{sessionId}", (string sessionId, AuthSessionStore sessions) =>
        {
            if (!sessions.TryGetSession(sessionId, out var session))
                return Results.NotFound(new AuthStatusResponse("expired", "Session expirée.", null, null));
            return Results.Ok(new AuthStatusResponse(
                session.Status,
                session.Error,
                session.Status == "approved" ? session.AppToken : null,
                session.User));
        });

        app.MapPost("/auth/discord/validate", async (TokenValidationRequest request, DiscordOAuthService oauth) =>
        {
            var result = await oauth.ValidateAppTokenAsync(request.Token, forceRoleCheck: true);
            return Results.Ok(new TokenValidationResponse(result.Valid, result.Reauthenticate, result.Error, result.Valid ? result.User : null));
        });

        app.MapGet("/auth/discord/callback", async (HttpContext context, DiscordOAuthService oauth, AuthSessionStore sessions) =>
        {
            context.Response.Headers["Cache-Control"] = "no-store, max-age=0";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";

            var code = context.Request.Query["code"].ToString();
            var state = context.Request.Query["state"].ToString();
            var error = context.Request.Query["error"].ToString();

            if (!string.IsNullOrWhiteSpace(error))
            {
                if (!string.IsNullOrWhiteSpace(state)) sessions.Deny(state, "Connexion Discord annulée.");
                return Html(OAuthPage.Build("Connexion annulée", "La connexion Discord a été annulée. Tu peux revenir dans CHIMERA.", false, null));
            }

            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
                return Html(OAuthPage.Build("Connexion impossible", "La demande est invalide ou expirée. Relance la connexion depuis CHIMERA.", false, null), 400);

            var result = await oauth.CompleteAsync(code, state);
            return Html(OAuthPage.Build(result.Success ? "Accès autorisé" : "Accès refusé", result.Message, result.Success, result.DisplayName));
        });

        // ===== Temps réel =====

        app.Map("/ws", branch => branch.Run(context => context.RequestServices.GetRequiredService<RealtimeHub>().HandleAsync(context)));

        // ===== Données (jeton d'application requis) =====

        // ===== SIGTAO =====

        var sigtao = app.MapGroup("/api/sigtao").AddEndpointFilter(AppWriteFilter(ArgosApps.Sigtao));

        sigtao.MapGet("/state", async (HttpContext context, DiscordOAuthService oauth, SigtaoService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(service.Snapshot(user));
        });

        sigtao.MapGet("/history", async (HttpContext context, DiscordOAuthService oauth, SigtaoService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(service.History(user));
        });

        // Statistiques de présence aux gardes (feuilles validées) : quiconque a accès à SIGTAO.
        sigtao.MapPost("/military", async (MilitaryRecord record, HttpContext context, DiscordOAuthService oauth, SigtaoService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveMilitaryAsync(user, record));
        });

        sigtao.MapPost("/military/{id}/entries", async (string id, DossierEntry entry, HttpContext context, DiscordOAuthService oauth, SigtaoService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.AddEntryAsync(user, id, entry));
        });

        sigtao.MapPost("/military/import", async (RosterImportRequest request, HttpContext context, DiscordOAuthService oauth, SigtaoService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.ImportRosterAsync(user, request.Text));
        });

        sigtao.MapPost("/accounts", async (UserAccount account, HttpContext context, DiscordOAuthService oauth, SigtaoService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveAccountAsync(user, account));
        });

        sigtao.MapPost("/accounts/{id}/reset", async (string id, HttpContext context, DiscordOAuthService oauth, SigtaoService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            if (user is null) return Results.Unauthorized();
            var result = await service.ResetAccessAsync(user, id);
            return result.Ok ? Results.Ok(result) : Results.BadRequest(result);
        });

        sigtao.MapPost("/reports", async (CompteRendu report, HttpContext context, DiscordOAuthService oauth, SigtaoService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveReportAsync(user, report));
        });

        sigtao.MapPost("/reports/{id}/delete",async (string id, HttpContext context, DiscordOAuthService oauth, SigtaoService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.DeleteDraftAsync(user, id));
        });

        // ===== ILIAS =====

        var ilias = app.MapGroup("/api/ilias").AddEndpointFilter(AppWriteFilter(ArgosApps.Ilias));

        ilias.MapGet("/state", async (HttpContext context, DiscordOAuthService oauth, IliasService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(service.Snapshot(user));
        });

        ilias.MapGet("/documents/{id}/file", async (string id, HttpContext context, DiscordOAuthService oauth, IliasService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            if (user is null) return Results.Unauthorized();
            var (doc, path, error) = service.OpenFile(user, id);
            return path is null || doc is null
                ? Results.NotFound(new OdeResult(false, error))
                : Results.File(path, doc.ContentType, doc.FileName);
        });

        ilias.MapPost("/documents", async (IliasDocumentRequest request, HttpContext context, DiscordOAuthService oauth, IliasService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveDocumentAsync(user, request));
        });

        ilias.MapPost("/categories", async (IliasCategory category, HttpContext context, DiscordOAuthService oauth, IliasService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveCategoryAsync(user, category));
        });

        ilias.MapPost("/formations", async (IliasFormation formation, HttpContext context, DiscordOAuthService oauth, IliasService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveFormationAsync(user, formation));
        });

        ilias.MapPost("/formations/{id}/modules", async (string id, IliasModuleRequest request, HttpContext context, DiscordOAuthService oauth, IliasService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SetModuleAsync(user, id, request));
        });

        ilias.MapPost("/quizzes", async (IliasQuiz quiz, HttpContext context, DiscordOAuthService oauth, IliasService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveQuizAsync(user, quiz));
        });

        ilias.MapPost("/quizzes/{id}/submit", async (string id, IliasSubmitRequest request, HttpContext context, DiscordOAuthService oauth, IliasService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            if (user is null) return Results.Unauthorized();
            var result = await service.SubmitAsync(user, id, request);
            return result is null ? Results.NotFound() : Results.Ok(result);
        });

        // ===== Intradef (navigateur) : lecture selon les rôles, modification par les administrateurs =====

        app.MapGet("/api/intradef/state", async (HttpContext context, DiscordOAuthService oauth, IntradefService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(service.Snapshot(user));
        });

        app.MapPost("/api/intradef/pages", async (IntradefPage page, HttpContext context, DiscordOAuthService oauth, IntradefService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveAsync(user, page));
        });

        app.MapPost("/api/intradef/pages/{id}/delete", async (string id, HttpContext context, DiscordOAuthService oauth, IntradefService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.DeleteAsync(user, id));
        });

        // ===== OPÉRA : ordres de mission, carte et suivi =====

        app.MapGet("/api/opera/state", async (HttpContext context, DiscordOAuthService oauth, OperaService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(service.Snapshot(user));
        });

        app.MapPost("/api/opera/orders", async (MissionOrder order, HttpContext context, DiscordOAuthService oauth, OperaService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveAsync(user, order));
        });

        app.MapPost("/api/opera/orders/{id}/delete", async (string id, HttpContext context, DiscordOAuthService oauth, OperaService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.DeleteAsync(user, id));
        });

        app.MapPost("/api/opera/orders/{id}/send", async (string id, OperaSendRequest request, HttpContext context, DiscordOAuthService oauth, OperaService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SendAsync(user, id, request));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(25L * 1024 * 1024));

        app.MapGet("/api/opera/maps/{map}", async (string map, HttpContext context, DiscordOAuthService oauth, OperaMapStore maps) =>
            await AuthenticateAsync(context, oauth) is null ? Results.Unauthorized() : Results.Ok(maps.Info(map)));

        app.MapGet("/api/opera/maps/{map}/{z:int}/{x:int}/{y:int}", async (string map, int z, int x, int y, HttpContext context,
            DiscordOAuthService oauth, OperaMapStore maps) =>
        {
            if (await AuthenticateAsync(context, oauth) is null) return Results.Unauthorized();
            return maps.Tile(map, z, x, y) is { } path
                ? Results.File(path, path.EndsWith(".webp", StringComparison.Ordinal) ? "image/webp" : "image/png")
                : Results.NotFound();
        });

        // ===== Messagerie =====

        // ===== Profils (personnages) : choix à la connexion =====
        app.MapGet("/api/me/profiles", async (HttpContext context, DiscordOAuthService oauth, ProfileService profiles) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(profiles.List(BearerToken(context)!, user));
        });
        app.MapPost("/api/me/profile", async (SelectProfileRequest request, HttpContext context, DiscordOAuthService oauth, ProfileService profiles) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            if (user is null) return Results.Unauthorized();
            var updated = profiles.Select(BearerToken(context)!, user, (request.Id ?? string.Empty).Trim());
            return updated is null ? Results.BadRequest(new OdeResult(false, "Ce profil n'est pas relié à ton compte Discord.")) : Results.Ok(updated);
        });

        // ===== Identité (première connexion) =====
        app.MapGet("/api/me/identity", async (HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(service.Identity(user));
        });
        app.MapPost("/api/me/identity", async (UserIdentity request, HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveIdentityAsync(user, request));
        });

        // ===== Notifications Discord (message privé du bot ARGOS) =====
        app.MapGet("/api/me/notifications", async (HttpContext context, DiscordOAuthService oauth, NotificationPreferencesService preferences) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(preferences.Get(user.DiscordId));
        });
        app.MapPost("/api/me/notifications", async (NotificationPreferences request, HttpContext context, DiscordOAuthService oauth,
            NotificationPreferencesService preferences) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(preferences.Save(user.DiscordId, request));
        });
        app.MapPost("/api/me/notifications/test", async (HttpContext context, DiscordOAuthService oauth, DiscordNotifier notifier) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await notifier.SendTestAsync(user, context.RequestAborted));
        });

        var mail = app.MapGroup("/api/mail").AddEndpointFilter(AppWriteFilter(ArgosApps.Mail));

        mail.MapGet("/state", async (HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(service.Snapshot(user));
        });

        mail.MapGet("/attachments/{id}", async (string id, HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            if (user is null) return Results.Unauthorized();
            var (attachment, path) = service.OpenAttachment(user, id);
            return path is null || attachment is null ? Results.NotFound() : Results.File(path, attachment.ContentType, attachment.Name);
        });

        mail.MapPost("/drafts", async (MailDraftRequest request, HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            if (user is null) return Results.Unauthorized();
            var result = await service.SaveDraftAsync(user, request);
            return result.Ok ? Results.Ok(result) : Results.BadRequest(result);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(40L * 1024 * 1024));
        mail.MapPost("/send", async (MailDraftRequest request, HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            if (user is null) return Results.Unauthorized();
            var result = await service.SendAsync(user, request);
            return result.Ok ? Results.Ok(result) : Results.BadRequest(result);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(40L * 1024 * 1024));
        mail.MapPost("/items/{id}", async (string id, MailFlagRequest request, HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.UpdateAsync(user, id, request));
        });

        mail.MapPost("/items/{id}/delete", async (string id, HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.DeleteAsync(user, id));
        });

        mail.MapPost("/trash/empty", async (HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.EmptyTrashAsync(user));
        });

        mail.MapPost("/contacts", async (MailContact contact, HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveContactAsync(user, contact));
        });

        mail.MapPost("/contacts/{id}/delete", async (string id, HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.DeleteContactAsync(user, id));
        });

        mail.MapPost("/signature", async (MailProfileRequest request, HttpContext context, DiscordOAuthService oauth, MailService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.SaveSignatureAsync(user, request));
        });

        // ===== Mes documents (Explorateur, Bloc-notes, Corbeille : tous les utilisateurs d'ARGOS) =====

        var files = app.MapGroup("/api/files");

        files.MapGet("/state", async (HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(service.Snapshot(user));
        });

        files.MapGet("/{id}/content", async (string id, HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            if (user is null) return Results.Unauthorized();
            var (entry, path) = service.Open(user, id);
            if (entry is null) return Results.NotFound();
            return path is null ? Results.Bytes([], entry.ContentType, entry.Name) : Results.File(path, entry.ContentType, entry.Name);
        });

        files.MapPost("/folders", async (FileFolderRequest request, HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.CreateFolderAsync(user, request));
        });

        files.MapPost("/upload", async (FileUploadRequest request, HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.UploadAsync(user, request));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(40L * 1024 * 1024));

        files.MapPost("/{id}/rename", async (string id, FileRenameRequest request, HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.RenameAsync(user, id, request));
        });

        files.MapPost("/{id}/move", async (string id, FileMoveRequest request, HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.MoveAsync(user, id, request));
        });

        files.MapPost("/{id}/copy", async (string id, FileMoveRequest request, HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.CopyAsync(user, id, request));
        });

        files.MapPost("/{id}/delete", async (string id, HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.DeleteAsync(user, id));
        });

        files.MapPost("/{id}/restore", async (string id, HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.RestoreAsync(user, id));
        });

        files.MapPost("/{id}/purge", async (string id, HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.PurgeAsync(user, id));
        });

        files.MapPost("/trash/empty", async (HttpContext context, DiscordOAuthService oauth, FilesService service) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await service.EmptyTrashAsync(user));
        });

        // ===== Imprimante virtuelle (file partagée du centre) =====

        var print = app.MapGroup("/api/printer");

        print.MapGet("/state", async (HttpContext context, DiscordOAuthService oauth, PrinterService printer) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : Results.Ok(printer.Snapshot(user));
        });

        print.MapGet("/jobs/{id}/image", async (string id, HttpContext context, DiscordOAuthService oauth, PrinterService printer) =>
        {
            if (await AuthenticateAsync(context, oauth) is null) return Results.Unauthorized();
            return printer.ImagePath(id) is { } path ? Results.File(path, "image/png") : Results.NotFound();
        });

        print.MapPost("/submit", async (PrintDocumentRequest request, HttpContext context, DiscordOAuthService oauth, PrinterService printer,
            DiscordWebhookService webhooks) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            if (user is null) return Results.Unauthorized();
            byte[]? png = null;
            try { if (!string.IsNullOrWhiteSpace(request.ImagePng)) png = Convert.FromBase64String(request.ImagePng); }
            catch (FormatException) { return Results.BadRequest(new OdeResult(false, "Image illisible.")); }
            var job = await printer.SubmitAsync(user, new PrintJob
            {
                Kind = string.IsNullOrWhiteSpace(request.Kind) ? "Document" : request.Kind.Trim(),
                Title = string.IsNullOrWhiteSpace(request.Title) ? "Document" : request.Title.Trim()
            }, png);
            return Results.Ok(new OdeResult(true, null, job.Id));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(20L * 1024 * 1024));

        print.MapPost("/jobs/{id}/reprint", async (string id, HttpContext context, DiscordOAuthService oauth, PrinterService printer) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await printer.ReprintAsync(user, id));
        });

        print.MapPost("/jobs/{id}/delete", async (string id, HttpContext context, DiscordOAuthService oauth, PrinterService printer) =>
        {
            var user = await AuthenticateAsync(context, oauth);
            return user is null ? Results.Unauthorized() : ToResult(await printer.DeleteAsync(user, id));
        });

        // ===== Intégrations serveur à serveur (clé ARGOS:AccessKey dans l'en-tête X-Argos-Key) =====

        // Notification de test, et base des futurs liens avec le serveur ARMA.
        // Corps : { "type": "notify", "title": "…", "text": "…", "appId": "…" } ; ?userId=… pour un seul joueur.
        app.MapPost("/api/integrations/notify", async (HttpContext context, RealtimeMessage message, RealtimeHub hub) =>
        {
            if (!HasIntegrationKey(context, accessKey))
                return Results.Unauthorized();

            var notification = message with { Type = RealtimeTypes.Notify, Token = null };
            var userId = context.Request.Query["userId"].ToString();
            var sent = string.IsNullOrWhiteSpace(userId)
                ? await hub.BroadcastAsync(notification, context.RequestAborted)
                : await hub.SendToUserAsync(userId, notification, context.RequestAborted, allProfiles: true);
            return Results.Ok(new { sent });
        });

        await app.RunAsync();
    }

    private static IResult ToResult(OdeResult result)
        => result.Ok ? Results.Ok(result) : Results.BadRequest(result);

    private static IResult Html(string html, int statusCode = 200)
        => Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, statusCode);

    /// <summary>
    /// Lecture : tout utilisateur ARGOS (l'ODE affiche le parc REMISE, la MCO lit l'ODE…).
    /// Écriture : réservée aux joueurs ayant le rôle Discord de l'application.
    /// </summary>
    private static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> AppWriteFilter(string appId)
        => async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            if (HttpMethods.IsGet(http.Request.Method))
                return await next(ctx);
            var user = await AuthenticateAsync(http, http.RequestServices.GetRequiredService<DiscordOAuthService>());
            if (user is null)
                return Results.Unauthorized();
            if (!AccessLevels.CanUse(user.Levels, appId))
                return Results.Json(new OdeResult(false, $"Accès refusé : ton rôle Discord ne permet pas d'utiliser {AppLabel(appId)}."),
                    statusCode: StatusCodes.Status403Forbidden);
            return await next(ctx);
        };

    private static string AppLabel(string appId) => appId switch
    {
        ArgosApps.Concerto => "CONCERTO",
        ArgosApps.Eureka => "EUREKA",
        ArgosApps.Ordres => "OPÉRA",
        ArgosApps.Tak => "TAK",
        _ => appId
    };

    private static string? BearerToken(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }

    private static async Task<ArgosUserDto?> AuthenticateAsync(HttpContext context, DiscordOAuthService oauth)
    {
        var token = BearerToken(context);
        if (string.IsNullOrEmpty(token))
            return null;
        var result = await oauth.ValidateAppTokenAsync(token, forceRoleCheck: false);
        return result.Valid ? result.User : null;
    }

    private static bool HasIntegrationKey(HttpContext context, string expected)
    {
        var provided = context.Request.Headers["X-Argos-Key"].ToString();
        if (string.IsNullOrEmpty(provided))
            return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(expected));
    }

    private sealed class StaticOptions<T>(T value) : Microsoft.Extensions.Options.IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
