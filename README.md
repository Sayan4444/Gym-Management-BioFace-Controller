# BioFace C# POC

This POC is a simple C# service-style console app for BioFace CRUD, attendance push listening, and RabbitMQ command consumption.

The Mantra SDK DLL is a .NET assembly, so this app references `MantraBioTimeDLL.dll` directly.

## Build

From `GoPoc`:

```bash
chmod +x scripts/build.sh
./scripts/build.sh
```

The script creates:

- `bin/BioFacePoc.exe`
- all SDK DLL dependencies copied beside it

## Usage

On this Linux development machine, run it through the launcher:

```bash
./scripts/run.sh
```

The app starts:

- Attendance SDK listener on `localhost:8000`
- RabbitMQ consumer for queue `bioface.commands`
- RabbitMQ publisher for queue `bioface.attendance`
- RabbitMQ publisher for confirmed device results on `bioface.command-results`

The command consumer and attendance publisher share one RabbitMQ TCP
connection and use separate AMQP channels.

Command retries and dead-letter messages use a dedicated publisher-confirm
channel. The original command is acknowledged only after RabbitMQ confirms
the replacement message.

Start the service:

```bash
./scripts/run.sh
```

The BioFace device must be configured to push attendance to `localhost:8000`.

Settings in `.env`:

- Server/listener IP: `localhost`
- Server/listener port: `8000`
- Device IP: `172.26.125.68`
- Device port: `5005`
- SDK device type: `2`
- Device routing key: `BIOMETRIC_DEVICE_KEY=gym-<gym-id>-primary` (required for production multi-gym deployments; empty is supported only for an existing single-device development bridge)
- RabbitMQ connection string: `RABBITMQ_CONNECTION_STRING=amqp://guest:guest@localhost:5672/%2F`
- RabbitMQ max retries before dead-lettering: `RABBITMQ_MAX_RETRIES=3`

The queue names are code defaults in `RabbitQueueNames.cs`: `bioface.commands`,
`bioface.attendance`, and `bioface.command-results`. The optional
`RABBITMQ_COMMAND_QUEUE`, `RABBITMQ_ATTENDANCE_QUEUE`, and
`RABBITMQ_COMMAND_RESULT_QUEUE` variables are only needed for a deployment with
non-standard queue names. Any overrides must be set identically on BioFace and
the backend.

## Attendance Event Message

Device pushes are published as persistent messages. GoPoc waits for a broker
confirmation before acknowledging the SDK callback.

```json
{
  "eventId": "deterministic-sha256-id",
  "machineNo": "1",
  "deviceType": 2,
  "userId": "1001",
  "verifyType": "face",
  "verifyMode": "0",
  "attendanceTime": "2026-07-11 09:30:00",
  "serialNo": "device-serial"
}
```

## RabbitMQ Command Message

Publish JSON to queue `bioface.commands`:

```json
{
  "command": "save_user",
  "userId": "1001",
  "name": "Test User",
  "password": "123456",
  "card": "",
  "privilege": 0,
  "enabled": true,
  "validFrom": "2026-07-16",
  "validTo": "2026-10-16"
}
```

`validFrom` and `validTo` are optional for backwards compatibility, but must
be supplied together in the SDK's `yyyy-MM-dd` format. When present, the
bridge saves the demographic record first and then calls
`SetUserValidDate`, allowing the terminal itself to reject access outside the
membership period while retaining the user's biometric templates.

Supported commands:

- `get_user`
- `save_user`
- `create_user`
- `update_user`
- `delete_user`
- `get_device_snapshot` (read-only; device metadata, capacity, clock, reduced user records, and attendance logs)

The dashboard snapshot command performs five SDK reads (metadata, capacity,
clock, stored users, and attendance logs) and is never
automatically retried by the bridge. It does not publish passwords, card
numbers, or biometric template bytes.

Device user IDs must be integers from `1` through `5000`. User names are
limited to 24 characters and are truncated by both the backend and bridge
before they are sent to the device.

Failed commands are retried up to `RABBITMQ_MAX_RETRIES` times. After that, the original message is moved to `bioface.commands.dead`.

For `create_user`, the bridge reads the saved user back from the terminal before
acknowledging the command. A successful, persistent result is then published to
`bioface.command-results`; the backend consumes it and stores the confirmed
device user ID in `users.biometric_id`.

The backend allocates and sends `userId`; the bridge never chooses biometric
IDs. `applicationUserId` is returned unchanged so the backend can associate the
confirmed device read-back with the correct application user.

## Windows Deployment

Copy these files together into the same directory:

- `BioFacePoc.exe`
- all DLLs copied into `bin` by `scripts/build.sh`

Then run:

```powershell
.\BioFacePoc.exe
```

No Wine is needed on Windows.
