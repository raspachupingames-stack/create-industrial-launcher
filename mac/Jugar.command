#!/bin/zsh
set -eu

app_dir="$(cd -- "$(dirname -- "$0")" && pwd -P)"
data_dir="$HOME/Library/Application Support/CreateIndustrialLauncher"
autoload -Uz is-at-least
if ! is-at-least 13.5 "$(/usr/bin/sw_vers -productVersion)"; then
  print -u2 "Este launcher requiere macOS 13.5 o posterior."
  exit 1
fi
node_version=v24.22.3
case "$(/usr/bin/uname -m)" in
  arm64) node_arch=arm64 ;;
  x86_64)
    if [[ "$(/usr/sbin/sysctl -n hw.optional.arm64 2>/dev/null || true)" == 1 ]]; then
      node_arch=arm64
    else
      node_arch=x64
    fi ;;
  *) print -u2 "Este Mac no tiene una arquitectura compatible."; exit 1 ;;
esac

case "$node_arch" in
  arm64) sha256=1d64136c8a43d648d1b3bad10797a4c995b1ca032d2bde8799de43b37f058fe5 ;;
  x64) sha256=4daeec962855c1a6e66cda398a25037319dc1bbd4a0939188b3547afbbfb6490 ;;
esac

runtime="node-$node_version-darwin-$node_arch"
node="$data_dir/Motor/$runtime"
if [[ ! -x "$node" ]]; then
  /bin/mkdir -p "$data_dir/Motor"
  work="$(/usr/bin/mktemp -d "$data_dir/Motor/node-instalacion.XXXXXXXX")"
  trap '/bin/rm -f -- "$work/node.tar.xz" "$work/bin/node"; /bin/rmdir -- "$work/bin" "$work" 2>/dev/null || true' EXIT
  print "Preparando el launcher para macOS ($node_arch)."
  /usr/bin/curl --fail --location --proto '=https' --proto-redir '=https' \
    --connect-timeout 15 --retry 2 --output "$work/node.tar.xz" \
    "https://nodejs.org/dist/$node_version/$runtime.tar.xz"
  actual="$(/usr/bin/shasum -a 256 "$work/node.tar.xz")"
  if [[ "${actual%% *}" != "$sha256" ]]; then
    print -u2 "Falló la verificación de la descarga del launcher."
    exit 1
  fi
  /usr/bin/tar -xf "$work/node.tar.xz" -C "$work" --strip-components 1 "$runtime/bin/node"
  /bin/mv -f "$work/bin/node" "$node"
  /bin/rm -f -- "$work/node.tar.xz"
  /bin/rmdir -- "$work/bin" "$work"
  trap - EXIT
fi

exec "$node" "$app_dir/Launcher/launcher.mjs" "$@"
