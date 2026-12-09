#!/bin/sh
# Installe Intelligent Cursor pour l'utilisateur courant (sans droits administrateur).
#
#   ./install.sh              installe ou met à jour
#   ./install.sh --autostart  idem, et lance l'app à l'ouverture de session
#   ./install.sh --uninstall  désinstalle (garde réglages et historique)
#
# L'exécutable va dans ~/.local/bin (il s'y met à jour tout seul), le lanceur dans le menu des applications.
set -eu
cd "$(dirname "$0")"

BIN="$HOME/.local/bin"
APPS="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
ICONS="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"
AUTOSTART="${XDG_CONFIG_HOME:-$HOME/.config}/autostart"
EXE="$BIN/intelligent-cursor"

if [ "${1:-}" = "--uninstall" ]; then
  pkill -f "$EXE" 2>/dev/null || true
  rm -f "$EXE" "$APPS/intelligent-cursor.desktop" "$ICONS/intelligent-cursor.png" "$AUTOSTART/intelligent-cursor.desktop"
  echo "✓ Intelligent Cursor est désinstallé (réglages gardés dans ~/.config/IntelligentCursor)."
  exit 0
fi

[ "$(uname -m)" = "x86_64" ] || { echo "✗ Cette version est pour les processeurs x86_64 (Intel/AMD)."; exit 1; }

mkdir -p "$BIN" "$APPS" "$ICONS"
pkill -f "$EXE" 2>/dev/null && sleep 1 || true
cp -f intelligent-cursor "$EXE.new" && chmod 755 "$EXE.new" && mv -f "$EXE.new" "$EXE"
cp -f intelligent-cursor.png "$ICONS/intelligent-cursor.png"

desktop() {
  cat <<DESKTOP
[Desktop Entry]
Type=Application
Name=Intelligent Cursor
GenericName=Assistant au curseur
Comment=Pose une question sur ce qui est à l'écran, à la voix ou par écrit
Exec=$EXE
Icon=intelligent-cursor
Terminal=false
Categories=Utility;
Keywords=claude;ia;ai;assistant;
StartupWMClass=intelligent-cursor
Actions=Ask;Settings;

[Desktop Action Ask]
Name=Poser une question écrite
Exec=$EXE --tap

[Desktop Action Settings]
Name=Réglages
Exec=$EXE --settings
DESKTOP
}
desktop > "$APPS/intelligent-cursor.desktop"
command -v update-desktop-database >/dev/null && update-desktop-database "$APPS" 2>/dev/null || true
command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q "${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor" 2>/dev/null || true

if [ "${1:-}" = "--autostart" ]; then
  mkdir -p "$AUTOSTART"
  desktop > "$AUTOSTART/intelligent-cursor.desktop"
  echo "→ Lancement à l'ouverture de session activé"
fi

echo "✓ Intelligent Cursor est installé : $EXE"

# Outils facultatifs (micro, voix) : on indique seulement ce qui manque.
missing=""
command -v parecord >/dev/null || command -v pw-record >/dev/null || command -v arecord >/dev/null || missing="$missing pulseaudio-utils"
command -v spd-say >/dev/null || command -v espeak-ng >/dev/null || missing="$missing speech-dispatcher"
[ -n "$missing" ] && echo "ℹ︎ Pour la voix, installe aussi :$missing (ex. sudo apt install$missing)"
case "${XDG_SESSION_TYPE:-}" in
  wayland) echo "ℹ︎ Session Wayland : au premier lancement, Réglages › Autorisations › Accès au clavier et à la souris." ;;
esac

case ":$PATH:" in *":$BIN:"*) ;; *) echo "ℹ︎ $BIN n'est pas dans ton PATH : lance l'app depuis le menu des applications." ;; esac
nohup "$EXE" >/dev/null 2>&1 &
echo "→ Intelligent Cursor démarre…"
