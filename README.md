# BioFace installation

BioFace uses one script for dependency installation, NuGet restore, build, and
startup on Linux, macOS, and Windows.

## Before running

- The BioFace terminal and RabbitMQ broker must be reachable from this computer.
- `MantraBioTimeSDK/Library/x64` must exist in the repository.
- On Windows, install
  [Git for Windows](https://git-scm.com/download/win) and use **Git Bash**.
- On macOS, install [Homebrew](https://brew.sh/). The script uses Homebrew when
  Mono or Wine is missing.

## Install and run

From the repository:

```bash
chmod +x scripts/run.sh
./scripts/run.sh
```

The script automatically:

1. detects Linux, macOS, or Windows;
2. installs missing Mono, Wine, and download helpers;
3. downloads NuGet and generates `packages/` when dependencies are missing;
4. builds the 64-bit `bin/BioFacePoc.exe`;
5. creates `.env` on a new installation;
6. starts BioFace directly on Windows or through Wine on Linux and macOS.

On the first run, the script creates `.env` and stops after building. Edit the
new file:

```dotenv
DEVICE_ID=1
DEVICE_IP=192.168.1.100
DEVICE_PORT=5005
DEVICE_PASSWORD=0
DEVICE_TYPE=2
BIOMETRIC_DEVICE_KEY=gym-1-primary

ATTENDANCE_IP=localhost
ATTENDANCE_PORT=8000

RABBITMQ_CONNECTION_STRING=amqp://guest:guest@localhost:5672/%2F
RABBITMQ_MAX_RETRIES=3
```

Then run the same command again:

```bash
./scripts/run.sh
```

Do not commit `.env`.

## Supported package managers

Automatic helper installation supports:

- Ubuntu/Debian: `apt-get`
- Fedora/RHEL: `dnf`
- Arch Linux: `pacman`
- openSUSE: `zypper`
- macOS: Homebrew
- Windows: `winget` from Git Bash

Administrator approval may be requested when system packages are missing.

## macOS note

The script can install Mono and Wine and build the bridge on macOS. The Mantra
SDK contains Windows-native x64 libraries, so actual device communication on
macOS—especially Apple Silicon—depends on Wine compatibility and should be
tested with the physical terminal.
