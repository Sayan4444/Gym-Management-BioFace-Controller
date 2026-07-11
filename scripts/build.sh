#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SDK_ROOT="$ROOT/MantraBioTimeSDK/Library/x64"
BIN="$ROOT/bin"
RABBITMQ_DLL="$ROOT/packages/RabbitMQ.Client.5.2.0/lib/net451/RabbitMQ.Client.dll"
EVENTSOURCE_DLL="$ROOT/packages/Microsoft.Diagnostics.Tracing.EventSource.Redist.1.1.28/lib/net40/Microsoft.Diagnostics.Tracing.EventSource.dll"

if [[ ! -d "$SDK_ROOT" ]]; then
  echo "Missing SDK directory: $SDK_ROOT" >&2
  exit 1
fi

if [[ ! -f "$RABBITMQ_DLL" ]]; then
  echo "Missing RabbitMQ.Client.dll: $RABBITMQ_DLL" >&2
  exit 1
fi

if [[ ! -f "$EVENTSOURCE_DLL" ]]; then
  echo "Missing Microsoft.Diagnostics.Tracing.EventSource.dll: $EVENTSOURCE_DLL" >&2
  exit 1
fi

mkdir -p "$BIN"
rm -f "$BIN/BioFaceBridge.exe" "$BIN/BioFaceCommandRunner.exe" "$BIN/bioface-poc" "$BIN/bioface-poc.exe"
cp "$SDK_ROOT"/*.dll "$BIN"/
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
  "$ROOT/AttendancePublisher.cs" \
  "$ROOT/AttendanceListener.cs" \
  "$ROOT/Commands.cs" \
  "$ROOT/RabbitMqConnection.cs" \
  "$ROOT/RabbitMqCommandConsumer.cs" \
  "$ROOT/Program.cs"

echo "Built:"
echo "  $BIN/BioFacePoc.exe"
