#!/usr/bin/env bash
# MemPilot Linux node upgrade (v0.95.0).
#
# Replaces the installed mempilot binary with a new build, restarts the installed
# systemd user units, and verifies they are active. If the new binary fails to
# become active, the previous binary (mempilot.prev) is restored and services are
# restarted again (automatic rollback). No root/sudo required; data is untouched.
set -euo pipefail

usage() {
  cat <<'USAGE'
usage: upgrade-linux-node.sh --bin <path> [options]

  --bin <path>          new mempilot binary (required)
  --prefix <dir>        install directory (default: $HOME/.local/bin)
  --unit-dir <dir>      systemd user unit dir (default: ${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user)
  --systemctl <cmd>     systemctl command (default: systemctl; injectable for tests)
  --dry-run             print actions without writing files or calling systemctl
  --allow-non-linux     bypass the Linux platform check (testing/preview only)
  --help, -h            show this help
USAGE
}

BIN=""
PREFIX="${HOME}/.local/bin"
UNIT_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
SYSTEMCTL="systemctl"
DRY_RUN=0
ALLOW_NON_LINUX=0

while [ $# -gt 0 ]; do
  case "$1" in
    --bin) [ $# -ge 2 ] || { echo "mempilot upgrade: --bin needs a value" >&2; exit 2; }; BIN="$2"; shift 2 ;;
    --prefix) [ $# -ge 2 ] || { echo "mempilot upgrade: --prefix needs a value" >&2; exit 2; }; PREFIX="$2"; shift 2 ;;
    --unit-dir) [ $# -ge 2 ] || { echo "mempilot upgrade: --unit-dir needs a value" >&2; exit 2; }; UNIT_DIR="$2"; shift 2 ;;
    --systemctl) [ $# -ge 2 ] || { echo "mempilot upgrade: --systemctl needs a value" >&2; exit 2; }; SYSTEMCTL="$2"; shift 2 ;;
    --dry-run) DRY_RUN=1; shift ;;
    --allow-non-linux) ALLOW_NON_LINUX=1; shift ;;
    --help|-h) usage; exit 0 ;;
    *) echo "mempilot upgrade: unknown option: $1" >&2; usage >&2; exit 2 ;;
  esac
done

if [ "$ALLOW_NON_LINUX" = 0 ]; then
  case "$(uname -s)" in
    Linux*) ;;
    *) echo "mempilot upgrade: this script is for Linux (use --allow-non-linux only for previews/tests)" >&2; exit 1 ;;
  esac
fi
if [ -z "$BIN" ] || [ ! -f "$BIN" ]; then
  echo "mempilot upgrade: --bin <path> is required and must exist" >&2
  exit 2
fi
if [ ! -s "$BIN" ]; then
  echo "mempilot upgrade: binary is empty: $BIN" >&2
  exit 1
fi
if [ ! -f "$PREFIX/mempilot" ]; then
  echo "mempilot upgrade: not installed at $PREFIX/mempilot; run install-linux-node.sh first" >&2
  exit 1
fi

SERVICES=()
if [ -f "$UNIT_DIR/mempilotd.service" ]; then SERVICES+=("mempilotd.service"); fi
if [ -f "$UNIT_DIR/mempilot-web.service" ]; then SERVICES+=("mempilot-web.service"); fi
if [ "${#SERVICES[@]}" -eq 0 ]; then
  echo "mempilot upgrade: no mempilot systemd user units found in $UNIT_DIR; run install-linux-node.sh first" >&2
  exit 1
fi

if [ "$DRY_RUN" = 0 ]; then
  if [ -x "$SYSTEMCTL" ]; then
    :
  elif command -v "$SYSTEMCTL" >/dev/null 2>&1; then
    :
  else
    echo "mempilot upgrade: systemctl not found ($SYSTEMCTL); install systemd or pass --systemctl" >&2
    exit 1
  fi
fi

if [ "$DRY_RUN" = 1 ]; then
  echo "[dry-run] cp $PREFIX/mempilot $PREFIX/mempilot.prev"
  echo "[dry-run] install -m 0755 $BIN $PREFIX/mempilot"
  for svc in "${SERVICES[@]}"; do
    echo "[dry-run] $SYSTEMCTL --user restart $svc"
    echo "[dry-run] $SYSTEMCTL --user is-active --quiet $svc"
  done
  echo "mempilot upgrade: dry-run complete (nothing changed)"
  exit 0
fi

cp "$PREFIX/mempilot" "$PREFIX/mempilot.prev"
tmp="$PREFIX/.mempilot.new.$$"
cp "$BIN" "$tmp"
chmod 755 "$tmp"
mv -f "$tmp" "$PREFIX/mempilot"

echo "mempilot upgrade: restarted ${SERVICES[*]}"
for svc in "${SERVICES[@]}"; do
  "$SYSTEMCTL" --user restart "$svc"
done

failed=0
for svc in "${SERVICES[@]}"; do
  if ! "$SYSTEMCTL" --user is-active --quiet "$svc"; then
    echo "mempilot upgrade: $svc is not active after restart" >&2
    failed=1
  fi
done

if [ "$failed" != 0 ]; then
  echo "mempilot upgrade: rolling back to $PREFIX/mempilot.prev" >&2
  rb="$PREFIX/.mempilot.rollback.$$"
  cp "$PREFIX/mempilot.prev" "$rb"
  chmod 755 "$rb"
  mv -f "$rb" "$PREFIX/mempilot"
  for svc in "${SERVICES[@]}"; do
    "$SYSTEMCTL" --user restart "$svc" || true
  done
  echo "mempilot upgrade: rolled back; check: journalctl --user -u mempilotd.service -n 50" >&2
  exit 1
fi

echo "mempilot upgrade: upgraded ${SERVICES[*]}; previous binary kept as $PREFIX/mempilot.prev"
echo "mempilot upgrade: next: mempilot health && mempilot doctor"
