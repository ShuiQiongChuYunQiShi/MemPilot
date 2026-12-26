#!/usr/bin/env bash
# MemPilot Linux node uninstaller (v0.95.0).
#
# Stops and disables the systemd user units, removes the units and binaries.
# The data directory is KEPT by default; pass --purge-data to delete it as well.
# No root/sudo required.
set -euo pipefail

usage() {
  cat <<'USAGE'
usage: uninstall-linux-node.sh [options]

  --prefix <dir>        install directory (default: $HOME/.local/bin)
  --unit-dir <dir>      systemd user unit dir (default: ${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user)
  --data-dir <dir>      data directory (default: $MEMPILOT_DATA_DIR, else XDG/HOME data dir)
  --purge-data          also delete the data directory (default: keep it)
  --systemctl <cmd>     systemctl command (default: systemctl; injectable for tests)
  --dry-run             print actions without removing files or calling systemctl
  --allow-non-linux     bypass the Linux platform check (testing/preview only)
  --help, -h            show this help
USAGE
}

PREFIX="${HOME}/.local/bin"
UNIT_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
DATA_DIR=""
PURGE_DATA=0
SYSTEMCTL="systemctl"
DRY_RUN=0
ALLOW_NON_LINUX=0

while [ $# -gt 0 ]; do
  case "$1" in
    --prefix) [ $# -ge 2 ] || { echo "mempilot uninstall: --prefix needs a value" >&2; exit 2; }; PREFIX="$2"; shift 2 ;;
    --unit-dir) [ $# -ge 2 ] || { echo "mempilot uninstall: --unit-dir needs a value" >&2; exit 2; }; UNIT_DIR="$2"; shift 2 ;;
    --data-dir) [ $# -ge 2 ] || { echo "mempilot uninstall: --data-dir needs a value" >&2; exit 2; }; DATA_DIR="$2"; shift 2 ;;
    --purge-data) PURGE_DATA=1; shift ;;
    --systemctl) [ $# -ge 2 ] || { echo "mempilot uninstall: --systemctl needs a value" >&2; exit 2; }; SYSTEMCTL="$2"; shift 2 ;;
    --dry-run) DRY_RUN=1; shift ;;
    --allow-non-linux) ALLOW_NON_LINUX=1; shift ;;
    --help|-h) usage; exit 0 ;;
    *) echo "mempilot uninstall: unknown option: $1" >&2; usage >&2; exit 2 ;;
  esac
done

if [ "$ALLOW_NON_LINUX" = 0 ]; then
  case "$(uname -s)" in
    Linux*) ;;
    *) echo "mempilot uninstall: this script is for Linux (use --allow-non-linux only for previews/tests)" >&2; exit 1 ;;
  esac
fi

default_data_dir() {
  if [ -n "${MEMPILOT_DATA_DIR:-}" ]; then echo "$MEMPILOT_DATA_DIR"; return; fi
  case "${XDG_DATA_HOME:-}" in
    /*) echo "$XDG_DATA_HOME/mempilot"; return ;;
  esac
  echo "$HOME/.local/share/mempilot"
}
if [ -z "$DATA_DIR" ]; then DATA_DIR="$(default_data_dir)"; fi

if [ "$PURGE_DATA" = 1 ]; then
  case "$DATA_DIR" in
    ""|"/"|"$HOME"|"$HOME/")
      echo "mempilot uninstall: refusing to purge unsafe data dir: '$DATA_DIR'" >&2
      exit 1
      ;;
  esac
fi

SERVICES=()
if [ -f "$UNIT_DIR/mempilotd.service" ]; then SERVICES+=("mempilotd.service"); fi
if [ -f "$UNIT_DIR/mempilot-web.service" ]; then SERVICES+=("mempilot-web.service"); fi

if [ "$DRY_RUN" = 0 ] && [ "${#SERVICES[@]}" -gt 0 ]; then
  if [ -x "$SYSTEMCTL" ]; then
    :
  elif command -v "$SYSTEMCTL" >/dev/null 2>&1; then
    :
  else
    echo "mempilot uninstall: systemctl not found ($SYSTEMCTL); pass --systemctl or remove units manually" >&2
    exit 1
  fi
fi

if [ "${#SERVICES[@]}" -eq 0 ]; then
  echo "mempilot uninstall: no systemd user units found in $UNIT_DIR"
else
  for svc in "${SERVICES[@]}"; do
    if [ "$DRY_RUN" = 1 ]; then
      echo "[dry-run] $SYSTEMCTL --user disable --now $svc"
      echo "[dry-run] rm -f $UNIT_DIR/$svc"
    else
      "$SYSTEMCTL" --user disable --now "$svc" || true
      rm -f "$UNIT_DIR/$svc"
    fi
  done
  if [ "$DRY_RUN" = 1 ]; then
    echo "[dry-run] $SYSTEMCTL --user daemon-reload"
  else
    "$SYSTEMCTL" --user daemon-reload || true
  fi
fi

for f in "$PREFIX/mempilot" "$PREFIX/mempilotd" "$PREFIX/mempilot.prev"; do
  if [ -e "$f" ] || [ -L "$f" ]; then
    if [ "$DRY_RUN" = 1 ]; then
      echo "[dry-run] rm -f $f"
    else
      rm -f "$f"
    fi
  fi
done

if [ "$PURGE_DATA" = 1 ]; then
  if [ -d "$DATA_DIR" ]; then
    if [ "$DRY_RUN" = 1 ]; then
      echo "[dry-run] rm -rf $DATA_DIR"
    else
      rm -rf -- "$DATA_DIR"
    fi
    echo "mempilot uninstall: purged data dir $DATA_DIR"
  else
    echo "mempilot uninstall: data dir not present: $DATA_DIR"
  fi
else
  echo "mempilot uninstall: data dir kept: $DATA_DIR (pass --purge-data to delete it)"
fi
echo "mempilot uninstall: done"
