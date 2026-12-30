#!/bin/bash
# Lancé par systemd avant chaque démarrage de CHIMERA (ExecStartPre).
# Après une mise à jour automatique, si la nouvelle version a raté trois démarrages de suite,
# la version précédente (data/updates/precedente) est remise en place.
cd "$(dirname "$0")" || exit 0
dir="data/updates"
mkdir -p "$dir"
count=$(cat "$dir/demarrages" 2>/dev/null || echo 0)
count=$((count + 1))
echo "$count" > "$dir/demarrages"
if [ "$count" -ge 4 ] && [ -d "$dir/precedente" ]; then
    echo "CHIMERA : la nouvelle version ne démarre pas, retour à la précédente."
    cp -a "$dir/precedente/." .
    chmod +x ARGOS.Server 2>/dev/null
    rm -rf "$dir/precedente"
    echo 0 > "$dir/demarrages"
fi
exit 0
