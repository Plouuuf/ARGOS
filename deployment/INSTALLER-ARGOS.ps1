<#
  Installation du serveur CHIMERA (Section Chimera) sur un VPS Windows.

  À lancer depuis le dossier qui contient ARGOS.Server.exe, en administrateur
  (le plus simple : clic droit sur INSTALLER-ARGOS.cmd > Exécuter en tant qu'administrateur).

  Ce que fait le script :
    1. demande les réglages Discord manquants (application, serveur, rôle d'accès) ;
       les secrets (secret OAuth, jeton du bot) se saisissent ici, sur le VPS, jamais ailleurs ;
    2. crée appsettings.Local.json (clé du serveur générée une fois, puis conservée) ;
    3. ouvre le port dans le pare-feu Windows ;
    4. installe une tâche planifiée qui démarre CHIMERA avec le VPS et le relance s'il s'arrête ;
    5. démarre CHIMERA et vérifie /health ;
    6. avec -Cartes : copie les cartes ARMA 3 d'OPÉRA sur le VPS (dossier data\cartes, reprise possible).

  Ensuite, le serveur se met à jour tout seul à partir des versions publiées sur GitHub.
  Relançable sans risque : les réglages existants sont conservés.

  Exemples :
    INSTALLER-ARGOS.cmd -PublicBaseUrl http://1.2.3.4:8092
    INSTALLER-ARGOS.cmd -Cartes                     (copie toutes les cartes ARMA 3)
    INSTALLER-ARGOS.cmd -Cartes -ListeCartes altis,stratis -ZoomMax 6
#>
param(
    # Adresse publique du serveur (sert au retour de la connexion Discord), ex. http://1.2.3.4:8092
    [string]$PublicBaseUrl = "",
    [int]$Port = 8092,
    [string]$ClientId = "",
    [string]$GuildId = "",
    # Rôle Discord obligatoire pour entrer dans CHIMERA (liste blanche).
    [string]$RequiredRoleId = "",
    [string]$EncadrementRoleIds = "",
    [string]$AdministrationRoleIds = "",
    # Rôle Discord autorisé à rédiger dans OPÉRA (les autres lisent seulement).
    [string]$OperaRoleIds = "",
    # Webhook du salon Discord qui reçoit les ordres de mission (OPÉRA).
    [string]$OperaWebhookUrl = "",
    # Jeton GitHub en lecture, seulement si le dépôt est privé (mise à jour automatique).
    [string]$GitHubToken = "",
    # Copie des cartes ARMA 3 pour OPÉRA.
    [switch]$Cartes,
    [string]$ListeCartes = "",
    [int]$ZoomMax = 0
)

$ErrorActionPreference = "Stop"
$Root = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$Exe = Join-Path $Root "ARGOS.Server.exe"
$LocalSettings = Join-Path $Root "appsettings.Local.json"
# Nom gardé tel quel : la mise à jour automatique du serveur redémarre cette tâche.
$TaskName = "ARGOS Server"

function Step($text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }
function Ok($text) { Write-Host "   OK  $text" -ForegroundColor Green }
function Warn($text) { Write-Host "   !!  $text" -ForegroundColor Yellow }
function Useful($value) { -not [string]::IsNullOrWhiteSpace($value) -and -not ([string]$value).StartsWith("CHANGE_ME") }
function Pick($param, $old) { if (Useful $param) { ([string]$param).Trim() } elseif (Useful $old) { [string]$old } else { "" } }
function Ask($label, $current) {
    if (Useful $current) { return $current }
    $value = Read-Host "   $label"
    return ([string]$value).Trim()
}
function AskSecret($label, $current) {
    if (Useful $current) { return $current }
    $secure = Read-Host "   $label (saisie masquée)" -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return ([Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)).Trim() }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
}

# --- Administrateur ---
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Lance ce script en administrateur (clic droit sur INSTALLER-ARGOS.cmd > Exécuter en tant qu'administrateur)."
}
if (-not (Test-Path $Exe)) { throw "ARGOS.Server.exe introuvable dans $Root. Place ce script dans le dossier du serveur CHIMERA." }

Write-Host "Installation du serveur CHIMERA dans $Root" -ForegroundColor White

$listener = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
if ($listener) {
    $owner = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
    if ($owner -and $owner.ProcessName -ne "ARGOS.Server") {
        throw "Le port $Port est déjà utilisé par « $($owner.ProcessName) ». Relance avec un autre port : INSTALLER-ARGOS.cmd -Port 8093 -PublicBaseUrl http://adresse:8093"
    }
}

# --- 1. Discord ---
Step "Application Discord"
$existing = $null
if (Test-Path $LocalSettings) {
    $existing = Get-Content $LocalSettings -Raw | ConvertFrom-Json
    Ok "Réglages existants trouvés : ils sont conservés."
}
$d = $existing.Discord
$publicBaseUrl = Ask "Adresse publique du serveur (ex. http://1.2.3.4:$Port)" (Pick $PublicBaseUrl $d.PublicBaseUrl)
$clientId = Ask "Client ID de l'application Discord" (Pick $ClientId $d.ClientId)
$clientSecret = AskSecret "Secret OAuth2 de l'application Discord" $d.ClientSecret
$guildId = Ask "ID du serveur Discord Section Chimera" (Pick $GuildId $d.GuildId)
$requiredRole = Ask "ID du rôle Discord qui donne accès à CHIMERA" (Pick $RequiredRoleId $d.RequiredRoleId)
$botToken = if ($d -and (Useful $d.BotToken)) { [string]$d.BotToken } else { AskSecret "Jeton du bot Discord (Entrée pour passer)" "" }
if (-not (Useful $clientId) -or -not (Useful $clientSecret) -or -not (Useful $publicBaseUrl)) {
    throw "Client ID, secret OAuth2 et adresse publique sont obligatoires."
}
Ok "Application Discord $clientId, serveur $guildId."

# --- 2. appsettings.Local.json ---
Step "Réglages du serveur"
$accessKey = $existing.ARGOS.AccessKey
if (-not (Useful $accessKey)) {
    $bytes = New-Object byte[] 48
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $accessKey = [Convert]::ToBase64String($bytes)
    Ok "Nouvelle clé de serveur générée."
}

# Les autres réglages saisis à la main dans le fichier (rôles CONCERTO, AppRoles…) sont gardés tels quels.
$settings = if ($existing) { $existing } else { [pscustomobject]@{} }
function SetProp($obj, $name, $value) {
    if ($obj.PSObject.Properties[$name]) { $obj.$name = $value } else { $obj | Add-Member -NotePropertyName $name -NotePropertyValue $value }
}
function Child($obj, $name) {
    if (-not $obj.PSObject.Properties[$name] -or $null -eq $obj.$name) { SetProp $obj $name ([pscustomobject]@{}) }
    return $obj.$name
}
SetProp $settings "Urls" "http://0.0.0.0:$Port"
SetProp (Child $settings "ARGOS") "AccessKey" $accessKey
$discord = Child $settings "Discord"
SetProp $discord "ClientId" $clientId
SetProp $discord "ClientSecret" $clientSecret
SetProp $discord "PublicBaseUrl" $publicBaseUrl.TrimEnd("/")
SetProp $discord "GuildId" $guildId
SetProp $discord "RequiredRoleId" $requiredRole
SetProp $discord "BotToken" $botToken
$levels = Child $discord "LevelRoles"
if (Useful $EncadrementRoleIds) { SetProp $levels "encadrement" $EncadrementRoleIds.Trim() }
if (Useful $AdministrationRoleIds) { SetProp $levels "administration" $AdministrationRoleIds.Trim() }
if (Useful $OperaRoleIds) { SetProp (Child $discord "AppRoles") "ordres" $OperaRoleIds.Trim() }
if (Useful $OperaWebhookUrl) { SetProp (Child $settings "Webhooks") "Opera" $OperaWebhookUrl.Trim() }
if (Useful $GitHubToken) { SetProp (Child $settings "Update") "GitHubToken" $GitHubToken.Trim() }
# Anciennes sections du serveur VDMS, sans objet sur CHIMERA.
foreach ($old in @("Efibi", "Simcall")) { if ($settings.PSObject.Properties[$old]) { $settings.PSObject.Properties.Remove($old) } }

$settings | ConvertTo-Json -Depth 8 | Set-Content -Path $LocalSettings -Encoding utf8
Ok "appsettings.Local.json écrit."
if (Useful $botToken) { Ok "Bot Discord configuré (synchronisation des rôles et notifications)." }
else { Warn "Pas de jeton de bot : relance le script et saisis-le quand il est demandé (supprime d'abord BotToken du fichier)." }
$opera = $settings.Webhooks.Opera
if (Useful $opera) { Ok "Ordres de mission publiés sur Discord (webhook OPÉRA configuré)." }
else { Warn "Pas de webhook pour OPÉRA : relancer avec -OperaWebhookUrl ""https://discord.com/api/webhooks/…""" }
Warn "Identifiants des rôles CONCERTO, accès aux applications (AppRoles) : à compléter dans $LocalSettings si besoin."

try {
    icacls $LocalSettings /inheritance:r /grant:r "*S-1-5-32-544:(F)" "*S-1-5-18:(F)" | Out-Null
    Ok "Accès au fichier réservé aux administrateurs."
} catch { Warn "Impossible de restreindre les droits du fichier." }

# --- 3. Pare-feu ---
Step "Pare-feu Windows (port $Port)"
$rule = Get-NetFirewallRule -DisplayName "CHIMERA $Port" -ErrorAction SilentlyContinue
if ($rule) { Ok "Règle déjà présente." }
else {
    New-NetFirewallRule -DisplayName "CHIMERA $Port" -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow | Out-Null
    Ok "Port $Port ouvert."
}

# --- 4. Démarrage automatique ---
Step "Démarrage automatique"
Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
Get-Process -Name "ARGOS.Server" -ErrorAction SilentlyContinue | Stop-Process -Force

# --- 6. Cartes ARMA 3 (serveur arrêté : la copie peut être longue) ---
if ($Cartes) {
    Step "Cartes ARMA 3 pour OPÉRA"
    Write-Host "   Source : atlas.plan-ops.fr (GameMapStorage). Interrompre avec Ctrl+C : relancer reprend où la copie s'est arrêtée." -ForegroundColor DarkGray
    $mapArgs = @("--cartes")
    if (Useful $ListeCartes) { $mapArgs += $ListeCartes }
    if ($ZoomMax -gt 0) { $mapArgs += @("--zoom-max", "$ZoomMax") }
    & $Exe @mapArgs
    if ($LASTEXITCODE -eq 0) { Ok "Cartes copiées dans $(Join-Path $Root 'data\cartes')." }
    else { Warn "Certaines cartes n'ont pas pu être copiées : relance le script avec -Cartes pour reprendre." }
}

$action = New-ScheduledTaskAction -Execute $Exe -WorkingDirectory $Root
$trigger = New-ScheduledTaskTrigger -AtStartup
$taskSettings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable
$taskPrincipal = New-ScheduledTaskPrincipal -UserId "SYSTEM" -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $taskSettings -Principal $taskPrincipal -Force | Out-Null
Ok "Tâche « $TaskName » installée (démarre avec le VPS, relancée en cas d'arrêt)."

# --- 5. Démarrage et vérification ---
Step "Démarrage"
Start-ScheduledTask -TaskName $TaskName
$healthy = $false
for ($i = 0; $i -lt 20 -and -not $healthy; $i++) {
    Start-Sleep -Seconds 1
    try {
        $health = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/health" -TimeoutSec 3
        $healthy = $health.status -eq "ok"
    } catch { }
}
if ($healthy) { Ok "CHIMERA répond sur http://127.0.0.1:$Port/health" }
else { Warn "CHIMERA ne répond pas encore. Lance ARGOS.Server.exe à la main pour voir le message d'erreur." }

Write-Host ""
Write-Host "Reste à faire une seule fois, dans le portail développeur Discord :" -ForegroundColor White
Write-Host "  OAuth2 > Redirects > ajouter : $($publicBaseUrl.TrimEnd('/'))/auth/discord/callback" -ForegroundColor Yellow
if (-not $Cartes) { Write-Host "Cartes ARMA 3 d'OPÉRA : relancer avec -Cartes pour les copier sur le VPS." -ForegroundColor White }
