#!/usr/bin/env bash
# MemPilot Linux node installer (v0.95.0).
#
# Installs the self-contained mempilot binary into ~/.local/bin and writes systemd
# user units for mempilotd.service and mempilot-web.service. No root/sudo required.
# Never touches the data directory contents. Safe to re-run (idempotent; restarts services).
set -euo pipefail

usage() {
  cat <<'USAGE'
usage: install-linux-node.sh [options]

  --bin <path>          mempilot binary to install (default: newest MemPilot-*-linux-x64
                        in the current directory or next to this script)
  --prefix <dir>        install directory for mempilot (default: $HOME/.local/bin)
  --unit-dir <dir>      systemd user unit dir (default: ${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user)
  --data-dir <dir>      pin a custom data dir in the units via MEMPILOT_DATA_DIR (default: unset)
  --web-host <addr>     pass --host to mempilot web in the unit (default: node.json / 127.0.0.1)
  --web-port <port>     pass --port to mempilot web in the unit (default: node.json / 52718)
  --no-web              do not install mempilot-web.service
  --no-daemon           do not install mempilotd.service
  --systemctl <cmd>     systemctl command (default: systemctl; injectable for tests)
  --dry-run             print actions without writing files or calling systemctl
  --allow-non-linux     bypass the Linux platform check (testing/preview only)
  --help, -h            show this help
USAGE
}

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN=""
PREFIX="${HOME}/.local/bin"
UNIT_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
DATA_DIR=""
WEB_HOST=""
WEB_PORT=""
INSTALL_DAEMON=1
INSTALL_WEB=1
SYSTEMCTL="systemctl"
DRY_RUN=0
ALLOW_NON_LINUX=0

while [ $# -gt 0 ]; do
  case "$1" in
    --bin) [ $# -ge 2 ] || { echo "mempilot install: --bin needs a value" >&2; exit 2; }; BIN="$2"; shift 2 ;;
    --prefix) [ $# -ge 2 ] || { echo "mempilot install: --prefix needs a value" >&2; exit 2; }; PREFIX="$2"; shift 2 ;;
    --unit-dir) [ $# -ge 2 ] || { echo "mempilot install: --unit-dir needs a value" >&2; exit 2; }; UNIT_DIR="$2"; shift 2 ;;
    --data-dir) [ $# -ge 2 ] || { echo "mempilot install: --data-dir needs a value" >&2; exit 2; }; DATA_DIR="$2"; shift 2 ;;
    --web-host) [ $# -ge 2 ] || { echo "mempilot install: --web-host needs a value" >&2; exit 2; }; WEB_HOST="$2"; shift 2 ;;
    --web-port) [ $# -ge 2 ] || { echo "mempilot install: --web-port needs a value" >&2; exit 2; }; WEB_PORT="$2"; shift 2 ;;
    --no-web) INSTALL_WEB=0; shift ;;
    --no-daemon) INSTALL_DAEMON=0; shift ;;
    --systemctl) [ $# -ge 2 ] || { echo "mempilot install: --systemctl needs a value" >&2; exit 2; }; SYSTEMCTL="$2"; shift 2 ;;
    --dry-run) DRY_RUN=1; shift ;;
    --allow-non-linux) ALLOW_NON_LINUX=1; shift ;;
    --help|-h) usage; exit 0 ;;
    *) echo "mempilot install: unknown option: $1" >&2; usage >&2; exit 2 ;;
  esac
done

if [ "$INSTALL_DAEMON" = 0 ] && [ "$INSTALL_WEB" = 0 ]; then
  echo "mempilot install: --no-daemon and --no-web cannot be used together" >&2
  exit 2
fi
if [ -n "$WEB_PORT" ]; then
  case "$WEB_PORT" in
    ''|*[!0-9]*) echo "mempilot install: --web-port must be a number" >&2; exit 2 ;;
  esac
  if [ "$WEB_PORT" -lt 0 ] || [ "$WEB_PORT" -gt 65535 ]; then
    echo "mempilot install: --web-port must be between 0 and 65535" >&2
    exit 2
  fi
fi
if [ "$ALLOW_NON_LINUX" = 0 ]; then
  case "$(uname -s)" in
    Linux*) ;;
    *) echo "mempilot install: this installer is for Linux (use --allow-non-linux only for previews/tests)" >&2; exit 1 ;;
  esac
fi

if [ -z "$BIN" ]; then
  BIN="$(ls -1 "$SCRIPT_DIR"/MemPilot-*-linux-x64 ./MemPilot-*-linux-x64 2>/dev/null | sort | tail -n 1 || true)"
fi
if [ -z "$BIN" ] || [ ! -f "$BIN" ]; then
  echo "mempilot install: binary not found (pass --bin <path> or place MemPilot-<ver>-linux-x64 here)" >&2
  exit 1
fi
if [ ! -s "$BIN" ]; then
  echo "mempilot install: binary is empty: $BIN" >&2
  exit 1
fi

if [ "$DRY_RUN" = 0 ]; then
  if [ -x "$SYSTEMCTL" ]; then
    :
  elif command -v "$SYSTEMCTL" >/dev/null 2>&1; then
    :
  else
    echo "mempilot install: systemctl not found ($SYSTEMCTL); install systemd or pass --systemctl" >&2
    exit 1
  fi
fi

echo "mempilot install: binary $BIN"
echo "mempilot install: prefix $PREFIX"
echo "mempilot install: units  $UNIT_DIR"
if [ -n "$DATA_DIR" ]; then echo "mempilot install: data   $DATA_DIR"; fi

# --- binary (atomic replace) ---
if [ "$DRY_RUN" = 1 ]; then
  echo "[dry-run] mkdir -p $PREFIX"
  echo "[dry-run] install -m 0755 $BIN $PREFIX/mempilot"
  echo "[dry-run] ln -sf $PREFIX/mempilot $PREFIX/mempilotd"
else
  mkdir -p "$PREFIX"
  tmp="$PREFIX/.mempilot.new.$$"
  cp "$BIN" "$tmp"
  chmod 755 "$tmp"
  mv -f "$tmp" "$PREFIX/mempilot"
  ln -sf "$PREFIX/mempilot" "$PREFIX/mempilotd"
fi

# --- unit files ---
write_unit() {
  local path="$1" description="$2" exec_line="$3"
  if [ "$DRY_RUN" = 1 ]; then
    echo "[dry-run] write $path (ExecStart=$exec_line)"
    return
  fi
  mkdir -p "$UNIT_DIR"
  {
    echo "[Unit]"
    echo "Description=$description"
    echo ""
    echo "[Service]"
    echo "Type=simple"
    echo "ExecStart=$exec_line"
    echo "Restart=always"
    echo "RestartSec=3"
    echo "KillSignal=SIGTERM"
    echo "TimeoutStopSec=15"
    if [ -n "$DATA_DIR" ]; then
      echo "Environment=\"MEMPILOT_DATA_DIR=$DATA_DIR\""
    fi
    echo ""
    echo "[Install]"
    echo "WantedBy=default.target"
  } > "$path"
}

WEB_EXEC="\"$PREFIX/mempilot\" web"
if [ -n "$WEB_HOST" ]; then WEB_EXEC="$WEB_EXEC --host $WEB_HOST"; fi
if [ -n "$WEB_PORT" ]; then WEB_EXEC="$WEB_EXEC --port $WEB_PORT"; fi

SERVICES=()
if [ "$INSTALL_DAEMON" = 1 ]; then
  write_unit "$UNIT_DIR/mempilotd.service" "MemPilot Linux compute node daemon" "\"$PREFIX/mempilot\" daemon"
  SERVICES+=("mempilotd.service")
fi
if [ "$INSTALL_WEB" = 1 ]; then
  write_unit "$UNIT_DIR/mempilot-web.service" "MemPilot Linux compute node web dashboard" "$WEB_EXEC"
  SERVICES+=("mempilot-web.service")
fi

if [ "$DRY_RUN" = 1 ]; then
  echo "[dry-run] $SYSTEMCTL --user daemon-reload"
  for svc in "${SERVICES[@]}"; do
    echo "[dry-run] $SYSTEMCTL --user enable $svc"
    echo "[dry-run] $SYSTEMCTL --user restart $svc"
  done
  echo "[dry-run] verify: $SYSTEMCTL --user is-active --quiet <service>"
  echo "mempilot install: dry-run complete (nothing changed)"
  exit 0
fi

"$SYSTEMCTL" --user daemon-reload
for svc in "${SERVICES[@]}"; do
  "$SYSTEMCTL" --user enable "$svc"
  "$SYSTEMCTL" --user restart "$svc"
done
failed=0
for svc in "${SERVICES[@]}"; do
  if ! "$SYSTEMCTL" --user is-active --quiet "$svc"; then
    echo "mempilot install: $svc is not active after start" >&2
    "$SYSTEMCTL" --user status "$svc" --no-pager >&2 || true
    failed=1
  fi
done
if [ "$failed" != 0 ]; then
  echo "mempilot install: service start failed; check: journalctl --user -u mempilotd.service -n 50" >&2
  echo "mempilot install: then run: mempilot health" >&2
  exit 1
fi
echo "mempilot install: installed ${SERVICES[*]}; next: mempilot health && mempilot doctor"
