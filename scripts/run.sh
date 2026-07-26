#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SDK_ROOT="$ROOT/MantraBioTimeSDK/Library/x64"
BIN="$ROOT/bin"
TOOLS="$ROOT/.tools"
NUGET_EXE="$TOOLS/nuget.exe"
PACKAGES_CONFIG="$ROOT/packages.config"
RABBITMQ_DLL="$ROOT/packages/RabbitMQ.Client.5.2.0/lib/net451/RabbitMQ.Client.dll"
EVENTSOURCE_DLL="$ROOT/packages/Microsoft.Diagnostics.Tracing.EventSource.Redist.1.1.28/lib/net40/Microsoft.Diagnostics.Tracing.EventSource.dll"
LOCK_DIRECTORY="$ROOT/.bioface.run.lock"
NUGET_URL="https://dist.nuget.org/win-x86-commandline/latest/nuget.exe"

OS_NAME=""
WINE_COMMAND=""

log() {
  printf '%s\n' "[BioFace] $*"
}

fail() {
  printf '%s\n' "[BioFace] ERROR: $*" >&2
  exit 1
}

has_command() {
  command -v "$1" >/dev/null 2>&1
}

run_as_root() {
  if [[ "$(id -u)" -eq 0 ]]; then
    "$@"
  elif has_command sudo; then
    sudo "$@"
  else
    fail "Administrator access is required to install: $*"
  fi
}

detect_os() {
  case "$(uname -s)" in
    Linux*)
      OS_NAME="linux"
      ;;
    Darwin*)
      OS_NAME="macos"
      ;;
    MINGW*|MSYS*|CYGWIN*)
      OS_NAME="windows"
      ;;
    *)
      fail "Unsupported operating system: $(uname -s)"
      ;;
  esac
}

has_wine() {
  has_command wine || has_command wine64
}

select_wine() {
  if has_command wine; then
    WINE_COMMAND="$(command -v wine)"
  elif has_command wine64; then
    WINE_COMMAND="$(command -v wine64)"
  else
    fail "Wine was not found after dependency installation."
  fi
}

install_linux_helpers() {
  local need_mono=false
  local need_wine=false
  local need_curl=false

  if ! has_command mono || ! has_command mcs; then
    need_mono=true
  fi
  if ! has_wine; then
    need_wine=true
  fi
  if ! has_command curl; then
    need_curl=true
  fi

  if [[ "$need_mono" == false && "$need_wine" == false && "$need_curl" == false ]]; then
    return
  fi

  log "Installing missing Linux helper packages..."

  if has_command apt-get; then
    local apt_packages=()
    [[ "$need_mono" == true ]] && apt_packages+=(mono-complete)
    [[ "$need_wine" == true ]] && apt_packages+=(wine)
    [[ "$need_curl" == true ]] && apt_packages+=(curl)
    run_as_root apt-get update
    run_as_root apt-get install -y "${apt_packages[@]}"
  elif has_command dnf; then
    local dnf_packages=()
    [[ "$need_mono" == true ]] && dnf_packages+=(mono-devel)
    [[ "$need_wine" == true ]] && dnf_packages+=(wine)
    [[ "$need_curl" == true ]] && dnf_packages+=(curl)
    run_as_root dnf install -y "${dnf_packages[@]}"
  elif has_command pacman; then
    local pacman_packages=()
    [[ "$need_mono" == true ]] && pacman_packages+=(mono)
    [[ "$need_wine" == true ]] && pacman_packages+=(wine)
    [[ "$need_curl" == true ]] && pacman_packages+=(curl)
    run_as_root pacman -Sy --needed --noconfirm "${pacman_packages[@]}"
  elif has_command zypper; then
    local zypper_packages=()
    [[ "$need_mono" == true ]] && zypper_packages+=(mono-devel)
    [[ "$need_wine" == true ]] && zypper_packages+=(wine)
    [[ "$need_curl" == true ]] && zypper_packages+=(curl)
    run_as_root zypper --non-interactive install "${zypper_packages[@]}"
  else
    fail "No supported Linux package manager found. Install Mono, Wine, and curl manually."
  fi
}

install_macos_helpers() {
  local need_mono=false
  local need_wine=false

  if ! has_command mono || ! has_command mcs; then
    need_mono=true
  fi
  if ! has_wine; then
    need_wine=true
  fi

  if [[ "$need_mono" == false && "$need_wine" == false ]]; then
    return
  fi

  if ! has_command brew; then
    fail "Homebrew is required to install Mono and Wine automatically. Install it from https://brew.sh and rerun this script."
  fi

  log "Installing missing macOS helper packages..."
  [[ "$need_mono" == true ]] && brew install mono
  [[ "$need_wine" == true ]] && brew install --cask wine-stable
}

refresh_windows_mono_path() {
  local program_files
  local mono_bin

  program_files="${PROGRAMFILES:-C:\\Program Files}"
  if has_command cygpath; then
    mono_bin="$(cygpath -u "$program_files\\Mono\\bin" 2>/dev/null || true)"
    if [[ -n "$mono_bin" && -d "$mono_bin" ]]; then
      PATH="$mono_bin:$PATH"
      export PATH
    fi
  fi
}

install_windows_helpers() {
  refresh_windows_mono_path
  if has_command mcs; then
    return
  fi

  if ! has_command winget.exe; then
    fail "Mono is missing and winget is unavailable. Install 64-bit Mono from https://www.mono-project.com/download/stable/ and rerun from Git Bash."
  fi

  log "Installing Mono with winget..."
  winget.exe install \
    --id Mono.Mono \
    --exact \
    --accept-package-agreements \
    --accept-source-agreements

  refresh_windows_mono_path
  has_command mcs || fail "Mono was installed, but mcs is not on PATH. Open a new Git Bash window and rerun ./scripts/run.sh."
}

install_helpers() {
  case "$OS_NAME" in
    linux)
      install_linux_helpers
      has_command mono || fail "Mono runtime is missing."
      has_command mcs || fail "Mono C# compiler is missing."
      select_wine
      ;;
    macos)
      has_command curl || fail "curl is required and is normally included with macOS."
      install_macos_helpers
      has_command mono || fail "Mono runtime is missing."
      has_command mcs || fail "Mono C# compiler is missing."
      select_wine
      ;;
    windows)
      install_windows_helpers
      ;;
  esac
}

download_nuget() {
  if [[ -f "$NUGET_EXE" ]]; then
    return
  fi

  mkdir -p "$TOOLS"
  log "Downloading NuGet CLI..."

  if has_command curl; then
    curl --fail --location --silent --show-error \
      "$NUGET_URL" \
      --output "$NUGET_EXE"
  elif [[ "$OS_NAME" == "windows" ]] && has_command powershell.exe && has_command cygpath; then
    local windows_destination
    windows_destination="$(cygpath -w "$NUGET_EXE")"
    powershell.exe -NoProfile -Command \
      "\$ProgressPreference='SilentlyContinue'; Invoke-WebRequest -Uri '$NUGET_URL' -OutFile '$windows_destination'"
  else
    fail "Unable to download NuGet because curl is unavailable."
  fi
}

restore_packages() {
  if [[ -f "$RABBITMQ_DLL" && -f "$EVENTSOURCE_DLL" ]]; then
    return
  fi

  download_nuget
  log "Restoring NuGet packages..."

  if [[ "$OS_NAME" == "windows" ]]; then
    "$NUGET_EXE" restore "$PACKAGES_CONFIG" \
      -PackagesDirectory "$ROOT/packages" \
      -NonInteractive
  else
    mono "$NUGET_EXE" restore "$PACKAGES_CONFIG" \
      -PackagesDirectory "$ROOT/packages" \
      -NonInteractive
  fi

  [[ -f "$RABBITMQ_DLL" ]] || fail "RabbitMQ.Client.dll was not restored."
  [[ -f "$EVENTSOURCE_DLL" ]] || fail "EventSource DLL was not restored."
}

build_bioface() {
  [[ -d "$SDK_ROOT" ]] || fail "Missing SDK directory: $SDK_ROOT"

  log "Building BioFace..."
  mkdir -p "$BIN"
  cp "$SDK_ROOT"/*.dll "$BIN"/
  cp -r "$SDK_ROOT"/Database "$BIN"/
  cp "$RABBITMQ_DLL" "$BIN"/
  cp "$EVENTSOURCE_DLL" "$BIN"/

  mcs \
    -sdk:4.5 \
    -platform:x64 \
    -out:"$BIN/BioFacePoc.exe" \
    -r:"$BIN/MantraBioTimeDLL.dll" \
    -r:"$BIN/RabbitMQ.Client.dll" \
    -r:"$BIN/Microsoft.Diagnostics.Tracing.EventSource.dll" \
    -r:System.Data \
    -r:System.Runtime.Serialization \
    "$ROOT/AppConfig.cs" \
    "$ROOT/RabbitQueueNames.cs" \
    "$ROOT/AttendancePublisher.cs" \
    "$ROOT/AttendanceListener.cs" \
    "$ROOT/Commands.cs" \
    "$ROOT/RabbitMqConnection.cs" \
    "$ROOT/RabbitMqCommandConsumer.cs" \
    "$ROOT/Program.cs"
}

ensure_configuration() {
  if [[ -f "$ROOT/.env" ]]; then
    return 0
  fi

  cp "$ROOT/.env.example" "$ROOT/.env"
  log "Created .env from .env.example."
  log "Edit $ROOT/.env with the device and RabbitMQ settings, then run this script again."
  return 1
}

acquire_lock() {
  if ! mkdir "$LOCK_DIRECTORY" 2>/dev/null; then
    fail "BioFace may already be running. If it is not, delete the stale directory: $LOCK_DIRECTORY"
  fi
}

release_lock() {
  rmdir "$LOCK_DIRECTORY" 2>/dev/null || true
}

run_bioface() {
  acquire_lock
  trap release_lock EXIT
  trap 'exit 130' INT
  trap 'exit 143' TERM

  log "Starting BioFace..."
  cd "$BIN"

  if [[ "$OS_NAME" == "windows" ]]; then
    "./BioFacePoc.exe"
  else
    WINEDEBUG=-all "$WINE_COMMAND" "./BioFacePoc.exe"
  fi
}

main() {
  detect_os

  [[ -f "$PACKAGES_CONFIG" ]] || fail "Missing packages.config."
  [[ -d "$SDK_ROOT" ]] || fail "Missing SDK directory: $SDK_ROOT"

  log "Detected operating system: $OS_NAME"
  install_helpers
  restore_packages
  build_bioface

  if ! ensure_configuration; then
    exit 0
  fi

  run_bioface
}

main "$@"
