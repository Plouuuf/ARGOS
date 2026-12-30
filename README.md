# CHIMERA

Logiciel interne de la **Section Chimera** (serveur de simulation ARMA 3) : un poste Windows 10 simulé,
accessible uniquement aux membres du Discord de la Section ayant le rôle d'accès. Connexion sous bandeau
« DIFFUSION RESTREINTE », réseau Ethernet « INTRADEF ».

Plateformes : **Windows**, **macOS**, **iPhone / iPad**, **Android** (.NET 9, Avalonia 11.3).

> Le dépôt, les projets et l'exécutable gardent leur nom technique historique (`ARGOS.*`, `ARGOS.exe`) :
> c'est ce qui permet aux postes déjà installés de recevoir les mises à jour. Tout ce qui est affiché s'appelle CHIMERA.

## Applications

| Application | Rôle |
|---|---|
| **CONCERTO** | Gestion de l'unité : dossiers des personnels, grades de l'armée de Terre, rôles et qualifications (affectation, fonctions, qualifications, compétences, services, cursus), synchronisés depuis Discord et modifiables à la main. |
| **EUREKA** | Documentation et publications internes, par public (tous, encadrement, RH / ADMIN). |
| **OPÉRA** | Ordres de mission : rédaction en cinq paragraphes, plan de la zone d'opérations sur carte ARMA 3, suivi de l'avancement (unités, objectifs, annotations, itinéraires, zones), export PDF, publication Discord, envoi par courriel. |
| **TAK** | Suivi tactique (à définir avec le script ARMA). |
| **OUTLOOK** | Messagerie interne (`@chimera.intradef`). |
| **Intradef** | Navigateur simulé : pages de l'intranet modifiables par les administrateurs, réservées par rôle Discord. |
| Accessoires | Explorateur, Bloc-notes, Calculatrice, Imprimante, Corbeille, Paramètres. |

## Arborescence

```text
src/ARGOS.Shared    Contrats communs, générateur PDF (ordres de mission)
src/ARGOS.Server    Serveur : Discord OAuth, WebSocket, API, cartes ARMA 3
src/ARGOS.App       Interface commune : écrans, bureau, applications, vue mobile
src/ARGOS.Desktop   Exécutable Windows + macOS
src/ARGOS.iOS       iPhone + iPad
src/ARGOS.Android   Android (APK)
```

## Installer le serveur (VPS Linux, Ubuntu / Debian x64)

C'est le cas du VPS OVH de la Section (Ubuntu 24.04, `54.39.231.141`). En SSH sur le VPS :

```bash
curl -fsSL https://github.com/Plouuuf/ARGOS/releases/latest/download/installer-chimera.sh | sudo bash -s -- --ip 54.39.231.141 --cartes
```

Le script télécharge la dernière version dans `/opt/chimera`, demande les réglages Discord (secrets saisis
masqués, sur le VPS uniquement), installe le service `chimera` (démarre avec le VPS, relancé s'il s'arrête),
ouvre le port 8092 et copie les cartes ARMA 3. Options : `--domaine nom.de.domaine` (HTTPS derrière Caddy ou nginx),
`--port`, `--zoom-max`, `--webhook-opera URL`. Journal : `journalctl -u chimera -f`.
Le serveur se met ensuite à jour tout seul ; si une nouvelle version ne démarre pas, la précédente revient.

## Installer le serveur (VPS Windows)

1. Dans le [portail développeur Discord](https://discord.com/developers/applications), créer l'application
   CHIMERA, puis **Bot › Reset Token** (aucun « Privileged Gateway Intent »). Inviter le bot sur le serveur
   Discord de la Section : `https://discord.com/oauth2/authorize?client_id=<ID>&scope=bot&permissions=0`.
2. Copier le paquet serveur (artefact « ARGOS-server » de la CI, ou ARGOS-server.zip de la dernière version publiée) dans un dossier du VPS, puis
   clic droit sur `INSTALLER-ARGOS.cmd` › *Exécuter en tant qu'administrateur*. Le script demande
   l'adresse publique, le Client ID, le secret OAuth2, l'ID du serveur Discord, le rôle d'accès et le jeton du bot.
   **Les secrets se saisissent uniquement sur le VPS.**
3. Ajouter l'adresse de retour affichée à la fin (`…/auth/discord/callback`) dans *OAuth2 › Redirects*.
4. Compléter si besoin `appsettings.Local.json` :
   - `Discord:ConcertoRoles` : pour chaque rôle CONCERTO, l'ID du rôle Discord correspondant (synchronisé à chaque connexion) ;
   - `Discord:AppRoles` : rôles qui ouvrent chaque application (`ordres` = rôle de rédaction OPÉRA ; tout le monde lit) ;
   - `Discord:LevelRoles` : encadrement, administration.

Options utiles : `-PublicBaseUrl`, `-Port`, `-OperaRoleIds`, `-OperaWebhookUrl`, `-EncadrementRoleIds`,
`-AdministrationRoleIds`. Relançable sans risque : les réglages existants sont gardés.

Le serveur se met ensuite à jour tout seul à partir des versions publiées sur GitHub, et distribue les mises à jour aux postes.

## Cartes ARMA 3 (OPÉRA)

Chaque ordre de mission choisit sa carte (Altis, Stratis, Tanoa, Malden, Livonia, VR). Sans copie sur le
serveur, OPÉRA affiche un quadrillage de grille ; avec la copie, la carte topographique. Pour copier les cartes
sur le VPS (source : atlas.plan-ops.fr, format GameMapStorage), serveur arrêté ou non :

```powershell
.\INSTALLER-ARGOS.cmd -Cartes                                  # toutes les cartes
.\INSTALLER-ARGOS.cmd -Cartes -ListeCartes altis,stratis -ZoomMax 6
# ou directement :
.\ARGOS.Server.exe --cartes altis,stratis --zoom-max 6
```

Les tuiles vont dans `data\cartes\<carte>\` (dossier modifiable par `Maps:Folder`). La copie reprend où elle
s'est arrêtée ; une carte supprimée du dossier redevient un quadrillage. Vérifier avec l'auteur
d'atlas.plan-ops.fr les conditions d'utilisation des cartes avant l'ouverture.

## Ordres de mission sur Discord

Créer un webhook dans le salon des ordres (salon › Modifier › Intégrations › Webhooks › Copier l'URL), puis :

```powershell
.\INSTALLER-ARGOS.cmd -OperaWebhookUrl "https://discord.com/api/webhooks/…"
```

L'adresse reste dans `appsettings.Local.json` (`Webhooks:Opera`), jamais dans le dépôt.

## Développement

```bash
dotnet run --project src/ARGOS.Server      # port 8092, réglages dans src/ARGOS.Server/appsettings.Local.json
dotnet run --project src/ARGOS.Desktop     # F11 : plein écran / fenêtre
dotnet test                                # tests serveur et captures d'écran (ARGOS_SCREENSHOTS=dossier)
```

Pour viser un serveur de test, placer un `argos.local.json` à côté de l'exécutable :
`{ "ServerUrl": "http://127.0.0.1:8092" }`.

iPhone / iPad et Android :

```bash
dotnet workload install ios android
dotnet build src/ARGOS.iOS -c Release -f net9.0-ios -r iossimulator-arm64
dotnet publish src/ARGOS.Android -c Release -f net9.0-android
```
