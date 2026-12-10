#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
VERSION="${1:-1.1.4}"
PKG_NAME="antipilot"
ARCH="amd64"
BUILD_ROOT="$(mktemp -d)"
STAGE_DIR="$BUILD_ROOT/${PKG_NAME}_${VERSION}_${ARCH}"
OUT_DIR="$REPO_ROOT/dist"

cleanup() {
    rm -rf "$BUILD_ROOT"
}
trap cleanup EXIT

mkdir -p \
    "$STAGE_DIR/DEBIAN" \
    "$STAGE_DIR/usr/bin" \
    "$STAGE_DIR/usr/share/antipilot" \
    "$STAGE_DIR/usr/share/applications" \
    "$STAGE_DIR/usr/share/icons/hicolor/scalable/apps" \
    "$OUT_DIR"

cp -r "$REPO_ROOT/linux/antipilot" "$STAGE_DIR/usr/share/antipilot/"
find "$STAGE_DIR/usr/share/antipilot" -type d -name "__pycache__" -exec rm -rf {} +

install -m 0755 "$SCRIPT_DIR/antipilot" "$STAGE_DIR/usr/bin/antipilot"
install -m 0644 "$SCRIPT_DIR/antipilot.desktop" "$STAGE_DIR/usr/share/applications/antipilot.desktop"
install -m 0644 "$SCRIPT_DIR/antipilot.svg" "$STAGE_DIR/usr/share/icons/hicolor/scalable/apps/antipilot.svg"

cat > "$STAGE_DIR/DEBIAN/control" <<EOF
Package: ${PKG_NAME}
Version: ${VERSION}
Section: utils
Priority: optional
Architecture: ${ARCH}
Maintainer: Realm <realmos.official@outlook.com>
Homepage: https://realm-os-official.github.io/AntiPilot-Website/
Depends: python3 (>= 3.10), python3-gi, gir1.2-gtk-4.0, gir1.2-adw-1, gstreamer1.0-pipewire, xdotool, wmctrl
Description: Local AI desktop control host for Antigravity and MCP clients
 AntiPilot provides a human-in-the-loop desktop control app and local
 MCP server for screenshots, mouse, keyboard, and window automation
 across Debian and Ubuntu desktops (Wayland portal and X11).
EOF

chmod 0755 "$STAGE_DIR/DEBIAN"
dpkg-deb --build --root-owner-group "$STAGE_DIR" "$OUT_DIR/${PKG_NAME}_${VERSION}_${ARCH}.deb"
echo "Built $OUT_DIR/${PKG_NAME}_${VERSION}_${ARCH}.deb"
