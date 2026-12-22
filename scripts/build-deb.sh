#!/usr/bin/env bash
# Builds a .deb from a self-contained linux-x64 publish.
# Usage: build-deb.sh <publish-dir> <package> <version> <app-id> <exe> <desktop-file> <icons-dir> <description> <out-dir>
# Installs to /opt/<package>, links /usr/bin/<exe>, and adds the desktop entry and the hicolor icons named <app-id>
# (<icons-dir> is packaging/icons/hicolor, from scripts/make-app-icons.swift).
set -euo pipefail
publish=$1 package=$2 version=$3 appid=$4 exe=$5 desktop=$6 icons=$7 description=$8 out=$9
# The brand's names (docs/BRANDS.md); Al Ummah Now unless AUN_BRAND names another
names=$(node "$(dirname "$0")/brands.mjs" values "${AUN_BRAND:-default}" viewer)
eval "$names"
root=$(mktemp -d)
mkdir -p "$root/DEBIAN" "$root/opt/$package" "$root/usr/bin" "$root/usr/share/applications"
cp -r "$publish"/. "$root/opt/$package/"
chmod 755 "$root/opt/$package/$exe"
ln -s "/opt/$package/$exe" "$root/usr/bin/$exe"
install -m644 "$desktop" "$root/usr/share/applications/$appid.desktop"
for png in "$icons"/*/apps/"$appid".png; do
  px=$(basename "$(dirname "$(dirname "$png")")")
  install -Dm644 "$png" "$root/usr/share/icons/hicolor/$px/apps/$appid.png"
done
size=$(du -sk "$root" | cut -f1)
# The file keeps the "-": GitHub renames a release file with a "~", and the manifest's address of it would lead nowhere.
# Debian versions sort "~" before release, so 0.1.0-preview.1 becomes 0.1.0~preview.1.
debversion=${version/-/\~}
# The viewer draws video with gtk4paintablesink (gstreamer1.0-gtk4); without it the viewer ends at start (v0.1.2). Ubuntu 26.04 and
# Debian 13 have it, Ubuntu 24.04 has not: the viewer's .deb needs 26.04, Studio's still installs on 24.04 (libadwaita 1.5).
video=""
if [ "$package" = "$BRAND_LINUX_NAME" ]; then
  video=", gstreamer1.0-gtk4"
else
  video=", gstreamer1.0-plugins-bad, gstreamer1.0-plugins-ugly, gstreamer1.0-libav, gstreamer1.0-pulseaudio, gstreamer1.0-pipewire"
fi
cat > "$root/DEBIAN/control" <<CONTROL
Package: $package
Version: $debversion
Architecture: amd64
Maintainer: $BRAND_MAINTAINER
Installed-Size: $size
Depends: libgtk-4-1, libadwaita-1-0 (>= 1.5), libsecret-1-0, gstreamer1.0-plugins-base, gstreamer1.0-plugins-good$video, libicu78 | libicu76 | libicu74 | libicu72 | libicu-dev, ca-certificates
Recommends: gstreamer1.0-plugins-bad, gstreamer1.0-libav, gnome-keyring
Section: video
Priority: optional
Homepage: $BRAND_HOMEPAGE
Description: $description
CONTROL
mkdir -p "$out"
dpkg-deb --root-owner-group --build "$root" "$out/${package}_${version}_amd64.deb"
rm -rf "$root"
