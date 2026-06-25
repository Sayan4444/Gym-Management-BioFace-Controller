#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SDK_ROOT="$ROOT/MantraBioTimeSDK/Library/x64"
BIN="$ROOT/bin"
RABBITMQ_DLL="$ROOT/packages/RabbitMQ.Client.5.2.0/lib/net451/RabbitMQ.Client.dll"

if [[ ! -d "$SDK_ROOT" ]]; then
  echo "Missing SDK directory: $SDK_ROOT" >&2
  exit 1
fi

if [[ ! -f "$RABBITMQ_DLL" ]]; then
  echo "Missing RabbitMQ.Client.dll: $RABBITMQ_DLL" >&2
  exit 1
fi

mkdir -p "$BIN"
rm -f "$BIN/BioFaceBridge.exe" "$BIN/bioface-poc" "$BIN/bioface-poc.exe"
cp "$SDK_ROOT"/*.dll "$BIN"/
cp "$RABBITMQ_DLL" "$BIN"/

mcs \
  -sdk:4.5 \
  -platform:x64 \
  -out:"$BIN/BioFacePoc.exe" \
  -r:"$BIN/MantraBioTimeDLL.dll" \
  -r:"$BIN/RabbitMQ.Client.dll" \
  -r:System.Data \
  -r:System.Runtime.Serialization \
  "$ROOT/AppConfig.cs" \
  "$ROOT/Program.cs"

echo "Built:"
echo "  $BIN/BioFacePoc.exe"

mcs \
  -sdk:4.5 \
  -platform:x64 \
  -out:"$BIN/BioFaceCommandRunner.exe" \
  -r:"$BIN/MantraBioTimeDLL.dll" \
  -r:System.Data \
  -r:System.Runtime.Serialization \
  "$ROOT/AppConfig.cs" \
  "$ROOT/CommandRunner.cs"

echo "  $BIN/BioFaceCommandRunner.exe"
