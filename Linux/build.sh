#!/bin/bash
# Construit la version Linux (x86_64) :
#   build/IntelligentCursor-Linux-x64          exécutable seul (mises à jour automatiques)
#   build/IntelligentCursor-Linux-x64.tar.gz   exécutable + install.sh + icône (première installation)
#
#   ./Linux/build.sh [version] [dépôt GitHub des mises à jour]
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION="${1:-1.0}"
REPO="${2:-}"
DOTNET=$(command -v dotnet || echo /usr/local/share/dotnet/dotnet)
OUT=build/linux
rm -rf "$OUT" build/linux-package
"$DOTNET" publish Linux/IntelligentCursor -c Release -r linux-x64 -p:Version="$VERSION" -p:UpdateRepo="$REPO" -o "$OUT" -nologo -v:quiet

cp "$OUT/intelligent-cursor" build/IntelligentCursor-Linux-x64
PKG=build/linux-package/intelligent-cursor
mkdir -p "$PKG"
cp "$OUT/intelligent-cursor" "$PKG/"
cp Linux/package/install.sh "$PKG/"
cp Linux/IntelligentCursor/Assets/AppIcon.png "$PKG/intelligent-cursor.png"
cp Linux/README.md "$PKG/LISEZMOI.md"
chmod 755 "$PKG/intelligent-cursor" "$PKG/install.sh"
# Archive reproductible (propriétaire neutre), lisible sur toute distribution.
tar --format=ustar -C build/linux-package -czf build/IntelligentCursor-Linux-x64.tar.gz intelligent-cursor 2>/dev/null \
  || tar -C build/linux-package -czf build/IntelligentCursor-Linux-x64.tar.gz intelligent-cursor
echo "→ Linux : build/IntelligentCursor-Linux-x64.tar.gz"
