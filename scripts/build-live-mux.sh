#!/usr/bin/env bash
# Ubuntu 24.04's plugins-bad does not ship the Rust fMP4 plugin. Bundle the same
# pinned build beside Studio in the .deb, tarball and Flatpak.
set -euo pipefail
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
curl --fail --retry 3 -L https://static.crates.io/crates/gst-plugin-fmp4/gst-plugin-fmp4-0.13.6.crate -o "$work/plugin.crate"
echo "d0b1f92f252a0ec17a1db62a6d0f3bd57bb36727d1d7b756b0a969571b7a7981  $work/plugin.crate" | sha256sum -c -
tar xf "$work/plugin.crate" -C "$work"
src="$work/gst-plugin-fmp4-0.13.6"
cargo build --manifest-path "$src/Cargo.toml" --release --locked
mkdir -p "$1"
cp "$src/target/release/libgstfmp4.so" "$1/"
cp "$src/LICENSE" "$1/gst-fmp4-LICENSE"
echo 'gst-plugin-fmp4 0.13.6 source: https://static.crates.io/crates/gst-plugin-fmp4/gst-plugin-fmp4-0.13.6.crate' >> "$1/gst-fmp4-LICENSE"
GST_PLUGIN_PATH="$src/target/release" gst-inspect-1.0 isofmp4mux
GST_PLUGIN_PATH="$src/target/release" gst-inspect-1.0 cmafmux
