#!/bin/zsh
# Publie une nouvelle version d'Intelligent Cursor dans les Releases GitHub.
# Les apps installées la détectent et se mettent à jour (Réglages › Général › Mises à jour).
#
#   ./scripts/release.sh 1.1 "Notes de version"
#
# Prérequis : gh (GitHub CLI) connecté (`gh auth login`), et le dépôt configuré en remote git
# (ou REPO=propriétaire/nom ./scripts/release.sh …).
# La version doit être signée avec le MÊME certificat que les apps installées, sinon elles la refuseront.
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION="${1:?Usage : ./scripts/release.sh <version> [notes]}"
NOTES="${2:-Intelligent Cursor $VERSION}"
PLIST="Resources/Info.plist"
APP="build/Intelligent Cursor.app"
ZIP="build/Intelligent-Cursor-$VERSION.zip"

command -v gh >/dev/null || { echo "✗ GitHub CLI introuvable : brew install gh"; exit 1; }
gh auth status >/dev/null 2>&1 || { echo "✗ gh n'est pas connecté : gh auth login"; exit 1; }

BUILD=$(( $(/usr/libexec/PlistBuddy -c "Print :CFBundleVersion" "$PLIST") + 1 ))
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $VERSION" "$PLIST"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $BUILD" "$PLIST"
echo "→ Version $VERSION ($BUILD)"

./scripts/build.sh
if codesign -dv "$APP" 2>&1 | grep -q "Signature=adhoc"; then
  echo "✗ Signature ad hoc : les apps installées refuseraient cette mise à jour. Configure un certificat (voir README)."
  exit 1
fi

rm -f "$ZIP"
ditto -c -k --keepParent "$APP" "$ZIP"
echo "→ Archive : $ZIP"

ASSETS=("$ZIP")
# Version Windows (si le SDK .NET est installé) : les PC Windows se mettent à jour depuis la même release.
DOTNET=$(command -v dotnet || echo /usr/local/share/dotnet/dotnet)
if [[ -x "$DOTNET" ]]; then
  WINEXE="build/IntelligentCursor-Windows.exe"
  # Le dépôt est intégré à l'exe : les PC Windows trouvent les mises à jour sans rien régler.
  WINREPO="${REPO:-$(gh repo view --json nameWithOwner -q .nameWithOwner 2>/dev/null || true)}"
  # Icône et propriétés de version (« Détails ») : le SDK les écrit dans l'exe même depuis macOS ; la publication
  # échoue si elles manquent (cible VerifyPublishedWin32Resources du .csproj). -v:quiet n'affiche que les erreurs/avertissements.
  "$DOTNET" publish Windows/IntelligentCursor -c Release -r win-x64 -p:Version="$VERSION" -p:UpdateRepo="$WINREPO" -o build/windows -nologo -v:quiet
  cp build/windows/IntelligentCursor.exe "$WINEXE"
  ASSETS+=("$WINEXE")
  echo "→ Windows : $WINEXE"
  # Version Linux : l'exécutable seul (mises à jour automatiques) et l'archive avec install.sh (première installation).
  ./Linux/build.sh "$VERSION" "$WINREPO"
  ASSETS+=("build/IntelligentCursor-Linux-x64" "build/IntelligentCursor-Linux-x64.tar.gz")
else
  echo "⚠︎ SDK .NET introuvable : release sans version Windows ni Linux"
fi

REPO_ARGS=()
[[ -n "${REPO:-}" ]] && REPO_ARGS=(--repo "$REPO")
gh release create "v$VERSION" "${ASSETS[@]}" --title "Intelligent Cursor $VERSION" --notes "$NOTES" "${REPO_ARGS[@]}"
echo "✓ Release v$VERSION publiée"
