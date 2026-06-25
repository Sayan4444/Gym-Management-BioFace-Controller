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
- `bin/BioFaceCommandRunner.exe`
- all SDK DLL dependencies copied beside it

## Usage

On this Linux development machine, run it through Wine:

```bash
wine ./bin/BioFacePoc.exe
```

The app starts:

- HTTP server on `0.0.0.0:5000`
- Attendance SDK listener on `172.26.125.177:8000`
- RabbitMQ consumer for queue `bioface.commands`
- Local command worker connection to `127.0.0.1:5055`

Device commands are executed by `BioFaceCommandRunner.exe` in a separate worker process. This keeps the Mantra push listener and TCP CRUD SDK calls isolated from each other.

Start both processes:

```bash
wine ./bin/BioFaceCommandRunner.exe
wine ./bin/BioFacePoc.exe
```

The BioFace device must be configured to push attendance to `172.26.125.177:8000`.

Settings in `.env`:

- HTTP server port: `5000`
- Server/listener IP: `172.26.125.177`
- Server/listener port: `8000`
- Device IP: `172.26.125.68`
- Device port: `5005`
- SDK device type: `2`
- RabbitMQ connection string: `RABBITMQ_CONNECTION_STRING=amqp://guest:guest@localhost:5672/%2F?queue=bioface.commands`
- Command worker port: `5055`

## HTTP Endpoints

```bash
curl http://localhost:5000/health
curl http://localhost:5000/attendance
curl http://localhost:5000/commands
```

Manual command dispatch for testing:

```bash
curl -X POST http://localhost:5000/commands \
  -H 'Content-Type: application/json' \
  -d '{"command":"get_user","userId":"1"}'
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
  "enabled": true
}
```

Supported commands:

- `get_user`
- `save_user`
- `create_user`
- `update_user`
- `delete_user`

## Windows Deployment

Copy these files together into the same directory:

- `BioFacePoc.exe`
- `BioFaceCommandRunner.exe`
- all DLLs copied into `bin` by `scripts/build.sh`

Then run:

```powershell
.\BioFacePoc.exe
```

No Wine is needed on Windows.
