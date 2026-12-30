#!/bin/bash
# Installation du serveur CHIMERA (Section Chimera) sur un VPS Linux (Ubuntu / Debian, x64).
#
# En une commande, depuis le VPS (en SSH) :
#   curl -fsSL https://github.com/Plouuuf/ARGOS/releases/latest/download/installer-chimera.sh | sudo bash -s -- [options]
#
# Options :
#   --domaine chimera.starlightmotion.fr   servi en HTTPS derrière le serveur web du VPS (nginx ou Caddy)
#   --ip 1.2.3.4                           sans domaine : http://1.2.3.4:8092 (non chiffré)
#   --port 8092                            port interne de CHIMERA
#   --cartes [altis,stratis,...]           copie les cartes ARMA 3 d'OPÉRA (toutes si aucune liste)
#   --zoom-max 6                           limite le niveau de détail des cartes (place disque)
#   --webhook-opera URL                    salon Discord des ordres de mission
#   --paquet ARGOS-server-linux.zip        installe ce paquet au lieu de le télécharger
#                                          (utilisé d'office s'il est dans le dossier courant)
#
# Le script demande ce qui manque (application Discord, serveur, rôle d'accès) ; les secrets
# (secret OAuth2, jeton du bot) se saisissent ici, masqués, et restent sur le VPS.
# Relançable sans risque : les réglages existants sont gardés. Ensuite, CHIMERA se met à jour tout seul.
set -euo pipefail

REPO="Plouuuf/ARGOS"
DIR="/opt/chimera"
USER_NAME="chimera"
PORT=8092
DOMAIN=""
IP=""
MAPS=""
MAPS_LIST=""
ZOOM=""
WEBHOOK=""
PACKAGE=""

while [ $# -gt 0 ]; do
    case "$1" in
        --domaine) DOMAIN="$2"; shift 2 ;;
        --ip) IP="$2"; shift 2 ;;
        --port) PORT="$2"; shift 2 ;;
        --cartes)
            MAPS=1
            if [ $# -ge 2 ] && [ "${2#--}" = "$2" ]; then MAPS_LIST="$2"; shift 2; else shift; fi ;;
        --zoom-max) ZOOM="$2"; shift 2 ;;
        --webhook-opera) WEBHOOK="$2"; shift 2 ;;
        --paquet) PACKAGE="$2"; shift 2 ;;
        *) echo "Option inconnue : $1"; exit 1 ;;
    esac
done

step() { printf '\n\033[1;36m== %s\033[0m\n' "$1"; }
ok() { printf '   \033[32mOK\033[0m  %s\n' "$1"; }
warn() { printf '   \033[33m!!\033[0m  %s\n' "$1"; }
ask() { local v; read -r -p "   $1 : " v </dev/tty; echo "$v"; }
ask_secret() { local v; read -r -s -p "   $1 (saisie masquée) : " v </dev/tty; echo >&2; echo "$v"; }

[ "$(id -u)" -eq 0 ] || { echo "Lance le script avec sudo."; exit 1; }
[ "$(uname -m)" = "x86_64" ] || { echo "CHIMERA est compilé pour Linux x64 (ce VPS : $(uname -m))."; exit 1; }
command -v python3 >/dev/null || apt-get install -y -qq python3 >/dev/null
command -v unzip >/dev/null || apt-get install -y -qq unzip >/dev/null
command -v curl >/dev/null || apt-get install -y -qq curl >/dev/null

echo "Installation du serveur CHIMERA dans $DIR"

# --- 1. Fichiers du serveur ---
[ -z "$PACKAGE" ] && [ -f "./ARGOS-server-linux.zip" ] && PACKAGE="./ARGOS-server-linux.zip"
step "Fichiers du serveur"
id "$USER_NAME" >/dev/null 2>&1 || useradd --system --home-dir "$DIR" --shell /usr/sbin/nologin "$USER_NAME"
mkdir -p "$DIR"
tmp=$(mktemp -d)
if [ -n "$PACKAGE" ]; then cp "$PACKAGE" "$tmp/serveur.zip"; ok "Paquet local : $PACKAGE"
else curl -fsSL "https://github.com/$REPO/releases/latest/download/ARGOS-server-linux.zip" -o "$tmp/serveur.zip"; fi
unzip -qo "$tmp/serveur.zip" -d "$tmp/serveur"
rm -f "$tmp/serveur/appsettings.Local.json"
systemctl stop chimera 2>/dev/null || true
cp -a "$tmp/serveur/." "$DIR/"
rm -rf "$tmp"
chmod +x "$DIR/ARGOS.Server" "$DIR/demarrage.sh" "$DIR/installer-chimera.sh" 2>/dev/null || true
mkdir -p "$DIR/data"
ok "Serveur copié ($(cat "$DIR/version.txt" 2>/dev/null || echo 'version inconnue'))."

# --- 2. Réglages ---
step "Application Discord et réglages"
SETTINGS="$DIR/appsettings.Local.json"
get() { python3 - "$SETTINGS" "$1" <<'PY'
import json, sys
try:
    node = json.load(open(sys.argv[1], encoding="utf-8-sig"))
    for part in sys.argv[2].split(":"):
        node = node[part]
    print(node if isinstance(node, str) and not node.startswith("CHANGE_ME") else "")
except Exception:
    print("")
PY
}
[ -f "$SETTINGS" ] && ok "Réglages existants trouvés : ils sont conservés."

if [ -n "$DOMAIN" ]; then PUBLIC="https://$DOMAIN"
elif [ -n "$IP" ]; then PUBLIC="http://$IP:$PORT"
else PUBLIC="$(get Discord:PublicBaseUrl)"; fi
if [ -z "$PUBLIC" ]; then
    DOMAIN=$(ask "Nom de domaine de CHIMERA (ex. chimera.starlightmotion.fr), vide pour utiliser l'IP")
    if [ -n "$DOMAIN" ]; then PUBLIC="https://$DOMAIN"
    else IP=$(curl -fsS -4 https://ifconfig.me 2>/dev/null || hostname -I | awk '{print $1}'); PUBLIC="http://$IP:$PORT"; fi
fi
case "$PUBLIC" in https://*) DOMAIN="${PUBLIC#https://}"; DOMAIN="${DOMAIN%%/*}" ;; esac

CLIENT_ID=$(get Discord:ClientId); [ -n "$CLIENT_ID" ] || CLIENT_ID=$(ask "Client ID de l'application Discord")
CLIENT_SECRET=$(get Discord:ClientSecret); [ -n "$CLIENT_SECRET" ] || CLIENT_SECRET=$(ask_secret "Secret OAuth2 de l'application Discord")
GUILD=$(get Discord:GuildId); [ -n "$GUILD" ] || GUILD=$(ask "ID du serveur Discord Section Chimera")
ROLE=$(get Discord:RequiredRoleId); [ -n "$ROLE" ] || ROLE=$(ask "ID du rôle Discord qui donne accès à CHIMERA")
BOT=$(get Discord:BotToken); [ -n "$BOT" ] || BOT=$(ask_secret "Jeton du bot Discord (Entrée pour passer)")
[ -n "$CLIENT_ID" ] && [ -n "$CLIENT_SECRET" ] || { echo "Client ID et secret OAuth2 sont obligatoires."; exit 1; }

if [ -n "$DOMAIN" ]; then LISTEN="http://127.0.0.1:$PORT"; else LISTEN="http://0.0.0.0:$PORT"; fi
SETTINGS="$SETTINGS" LISTEN="$LISTEN" PUBLIC="$PUBLIC" CLIENT_ID="$CLIENT_ID" CLIENT_SECRET="$CLIENT_SECRET" \
GUILD="$GUILD" ROLE="$ROLE" BOT="$BOT" WEBHOOK="$WEBHOOK" python3 <<'PY'
import json, os, secrets
path = os.environ["SETTINGS"]
try:
    s = json.load(open(path, encoding="utf-8-sig"))
except Exception:
    s = {}
def child(o, k):
    if not isinstance(o.get(k), dict):
        o[k] = {}
    return o[k]
s["Urls"] = os.environ["LISTEN"]
argos = child(s, "ARGOS")
if not argos.get("AccessKey") or str(argos["AccessKey"]).startswith("CHANGE_ME"):
    argos["AccessKey"] = secrets.token_urlsafe(48)
d = child(s, "Discord")
d["ClientId"] = os.environ["CLIENT_ID"]
d["ClientSecret"] = os.environ["CLIENT_SECRET"]
d["PublicBaseUrl"] = os.environ["PUBLIC"].rstrip("/")
d["GuildId"] = os.environ["GUILD"]
d["RequiredRoleId"] = os.environ["ROLE"]
d["BotToken"] = os.environ["BOT"]
if os.environ["WEBHOOK"]:
    child(s, "Webhooks")["Opera"] = os.environ["WEBHOOK"]
json.dump(s, open(path, "w", encoding="utf-8"), indent=2, ensure_ascii=False)
PY
chown -R "$USER_NAME:$USER_NAME" "$DIR"
chmod 600 "$SETTINGS"
ok "appsettings.Local.json écrit (lisible par le service seulement)."
[ -n "$BOT" ] && ok "Bot Discord configuré." || warn "Pas de jeton de bot : la synchronisation des rôles CONCERTO attendra."
[ -n "$(get Webhooks:Opera)" ] && ok "Webhook OPÉRA configuré." || warn "Pas de webhook OPÉRA : relancer avec --webhook-opera URL."
warn "Rôles CONCERTO et AppRoles (rôle de rédaction OPÉRA) : à compléter dans $SETTINGS si besoin."

# --- 3. Cartes ARMA 3 ---
if [ -n "$MAPS" ]; then
    step "Cartes ARMA 3 pour OPÉRA"
    echo "   Source : atlas.plan-ops.fr. Interrompre avec Ctrl+C : relancer reprend où la copie s'est arrêtée."
    echo "   Place libre : $(df -h "$DIR" | awk 'NR==2 {print $4}')"
    args=(--cartes)
    [ -n "$MAPS_LIST" ] && args+=("$MAPS_LIST")
    [ -n "$ZOOM" ] && args+=(--zoom-max "$ZOOM")
    if (cd "$DIR" && sudo -u "$USER_NAME" ./ARGOS.Server "${args[@]}"); then ok "Cartes copiées dans $DIR/data/cartes."
    else warn "Certaines cartes n'ont pas pu être copiées : relancer avec --cartes pour reprendre."; fi
fi

# --- 4. Service systemd ---
step "Service CHIMERA (démarre avec le VPS, relancé s'il s'arrête)"
cat > /etc/systemd/system/chimera.service <<UNIT
[Unit]
Description=CHIMERA - Section Chimera
After=network-online.target
Wants=network-online.target

[Service]
User=$USER_NAME
WorkingDirectory=$DIR
ExecStartPre=/bin/bash $DIR/demarrage.sh
ExecStart=$DIR/ARGOS.Server
Restart=always
RestartSec=5
Environment=DOTNET_gcServer=0
Environment=DOTNET_GCHeapHardLimit=0x30000000

[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable -q chimera
systemctl restart chimera
ok "Service chimera installé."

# --- 5. Accès depuis internet ---
step "Accès depuis internet"
if [ -n "$DOMAIN" ]; then
    if [ -d /etc/caddy ] && command -v caddy >/dev/null; then
        # Bloc à part (chimera.caddy) importé par le Caddyfile : la configuration de l'intranet n'est pas touchée.
        printf '%s {\n\tencode gzip\n\treverse_proxy 127.0.0.1:%s\n}\n' "$DOMAIN" "$PORT" > /etc/caddy/chimera.caddy
        cp /etc/caddy/Caddyfile "/etc/caddy/Caddyfile.avant-chimera"
        if ! grep -qE '^\s*import\s+(\*\.caddy|/etc/caddy/\*\.caddy|chimera\.caddy|/etc/caddy/chimera\.caddy)\s*$' /etc/caddy/Caddyfile; then
            printf '\nimport /etc/caddy/chimera.caddy\n' >> /etc/caddy/Caddyfile
        fi
        if caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile >/dev/null 2>&1; then
            systemctl reload caddy
            ok "Caddy : https://$DOMAIN (certificat automatique, intranet inchangé)."
        else
            cp /etc/caddy/Caddyfile.avant-chimera /etc/caddy/Caddyfile
            rm -f /etc/caddy/chimera.caddy
            warn "Configuration Caddy refusée : Caddyfile remis comme avant. Voir « caddy validate --config /etc/caddy/Caddyfile »."
        fi
    elif [ -d /etc/nginx ] && command -v nginx >/dev/null; then
        cat > /etc/nginx/sites-available/chimera <<NGINX
server {
    listen 80;
    server_name $DOMAIN;
    client_max_body_size 30m;
    location / {
        proxy_pass http://127.0.0.1:$PORT;
        proxy_http_version 1.1;
        proxy_set_header Upgrade \$http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host \$host;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto \$scheme;
        proxy_read_timeout 3600s;
    }
}
NGINX
        ln -sf /etc/nginx/sites-available/chimera /etc/nginx/sites-enabled/chimera
        nginx -t -q && systemctl reload nginx
        if ! command -v certbot >/dev/null; then apt-get install -y -qq certbot python3-certbot-nginx >/dev/null || true; fi
        if command -v certbot >/dev/null && certbot --nginx -d "$DOMAIN" --non-interactive --agree-tos --register-unsafely-without-email --redirect -q; then
            ok "nginx : https://$DOMAIN (certificat Let's Encrypt)."
        else
            warn "Certificat impossible pour l'instant (le DNS de $DOMAIN pointe-t-il sur ce VPS ?). Relancer le script ensuite."
        fi
    else
        warn "Ni nginx ni Caddy trouvés : CHIMERA écoute sur 127.0.0.1:$PORT, à brancher sur le serveur web du VPS pour $DOMAIN."
    fi
    command -v ufw >/dev/null && ufw status | grep -q active && { ufw allow 80/tcp >/dev/null; ufw allow 443/tcp >/dev/null; }
else
    if command -v ufw >/dev/null && ufw status | grep -q active; then ufw allow "$PORT/tcp" >/dev/null; ok "Port $PORT ouvert (ufw)."; fi
    warn "Sans domaine, les échanges ne sont pas chiffrés."
fi

# --- 6. Vérification ---
step "Vérification"
for _ in $(seq 1 20); do
    if curl -fsS "http://127.0.0.1:$PORT/health" 2>/dev/null | grep -q ok; then healthy=1; break; fi
    sleep 1
done
if [ -n "${healthy:-}" ]; then ok "CHIMERA répond (http://127.0.0.1:$PORT/health)."
else warn "CHIMERA ne répond pas encore : voir « journalctl -u chimera -n 50 »."; fi

echo
echo "Adresse à donner aux postes : $PUBLIC"
echo "Reste à faire une seule fois, dans le portail développeur Discord :"
printf '  OAuth2 > Redirects > ajouter : \033[33m%s/auth/discord/callback\033[0m\n' "${PUBLIC%/}"
[ -z "$MAPS" ] && echo "Cartes ARMA 3 d'OPÉRA : relancer avec --cartes pour les copier sur le VPS."
echo "Journal du serveur : journalctl -u chimera -f"
