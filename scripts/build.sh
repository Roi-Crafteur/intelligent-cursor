#!/bin/zsh
# Compile et emballe Intelligent Cursor dans build/Intelligent Cursor.app
set -euo pipefail
cd "$(dirname "$0")/.."

APP="build/Intelligent Cursor.app"
swift build -c release

if [[ ! -f Resources/AppIcon.icns ]]; then
  echo "→ Génération de l'icône"
  TMP=$(mktemp -d)
  swift scripts/make_icon.swift "$TMP"
  iconutil -c icns "$TMP/AppIcon.iconset" -o Resources/AppIcon.icns
  rm -rf "$TMP"
fi

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$(swift build -c release --show-bin-path)/IntelligentCursor" "$APP/Contents/MacOS/"
cp Resources/Info.plist "$APP/Contents/"
cp Resources/AppIcon.icns "$APP/Contents/Resources/"

# Signature stable = autorisations macOS (Accessibilité, écran, micro) conservées entre deux compilations.
# Ordre : $CODESIGN_IDENTITY, certificat « Apple Development », certificat « IntelligentCursor Dev », ad hoc.
IDENTITY="${CODESIGN_IDENTITY:-}"
if [[ -z "$IDENTITY" ]]; then
  IDENTITY=$(security find-identity -v -p codesigning | grep -E '"(Apple Development|IntelligentCursor Dev)' | head -1 | awk '{print $2}')
fi
if [[ -n "$IDENTITY" ]]; then
  codesign --force --deep --options runtime \
    --entitlements Resources/IntelligentCursor.entitlements --sign "$IDENTITY" "$APP"
else
  echo "⚠︎ Aucun certificat de signature : signature ad hoc (les autorisations sauteront à chaque compilation)."
  codesign --force --deep --sign - "$APP"
fi

echo "✓ $APP"
