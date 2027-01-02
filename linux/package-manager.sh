#!/bin/bash
# Builds the release archive LPS-Manager-<version>-linux.tar.gz of Live Photo Show Manager in linux/dist/:
# the launcher, the part of lpsbasic that it uses (only the Python standard library is needed), its guide.
#   linux/package-manager.sh
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(dirname "$HERE")"
VERSION="$(sed -n 's/^VERSION = "\(.*\)"/\1/p' "$HERE/lpsbasic/info.py")"
NAME="LPS-Manager-$VERSION-linux"
OUT="$HERE/dist"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

mkdir -p "$STAGE/$NAME/lpsbasic" "$OUT"
for f in __init__.py info.py ini.py config.py discovery.py copyto.py manager.py manager.html logo.png favicon.ico; do
    cp "$HERE/lpsbasic/$f" "$STAGE/$NAME/lpsbasic/"
done
cp "$HERE/manager/lps-manager" "$STAGE/$NAME/"
chmod 755 "$STAGE/$NAME/lps-manager"
cp "$ROOT/docs/MANAGER-USER-GUIDE.md" "$ROOT/LICENSE" "$STAGE/$NAME/"
# everything it imports is in the archive
(cd "$STAGE/$NAME" && python3 -B -c "import lpsbasic.manager")
tar -C "$STAGE" --owner=0 --group=0 -czf "$OUT/$NAME.tar.gz" "$NAME"
(cd "$OUT" && sha256sum "$NAME.tar.gz" > "$NAME.tar.gz.sha256")
echo "$OUT/$NAME.tar.gz"
