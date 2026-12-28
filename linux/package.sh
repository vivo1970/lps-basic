#!/bin/bash
# Builds the release archive LPS-Basic-<version>-linux.tar.gz in linux/dist/.
#   linux/package.sh
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(dirname "$HERE")"
VERSION="$(sed -n 's/^VERSION = "\(.*\)"/\1/p' "$HERE/lpsbasic/info.py")"
NAME="LPS-Basic-$VERSION-linux"
OUT="$HERE/dist"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

mkdir -p "$STAGE/$NAME" "$OUT"
cp -r "$HERE/lpsbasic" "$STAGE/$NAME/"
find "$STAGE/$NAME" -name '__pycache__' -prune -exec rm -rf {} +
cp "$HERE/setup/setup-pi.sh" "$STAGE/$NAME/"
chmod 755 "$STAGE/$NAME/setup-pi.sh"
cp "$ROOT/docs/RASPBERRY-PI-USER-GUIDE.md" "$ROOT/LICENSE" "$STAGE/$NAME/"
tar -C "$STAGE" --owner=0 --group=0 -czf "$OUT/$NAME.tar.gz" "$NAME"
(cd "$OUT" && sha256sum "$NAME.tar.gz" > "$NAME.tar.gz.sha256")
echo "$OUT/$NAME.tar.gz"
