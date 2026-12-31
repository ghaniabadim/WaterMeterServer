# Meter Terminal Simulator

This console application emulates the terminal side of the remote firmware
upgrade protocol:

`Handshake -> Report -> 430C -> 4304 -> 4305 -> (4305 + 4306 -> 4307)* -> 4304 -> End Frame`

It also provides a general read-command scenario that performs a handshake,
reports an empty initial batch, receives one queued read command, returns the
configured object payload, and validates the server's normal End Frame.

## Server prerequisites

1. Register the simulator meter ID in the `devices` table.
2. Create an active `FirmwareUpgradeRequest` in the `Idle` state.
3. Ensure its firmware file path is readable by the WorkerService.
4. Ensure the request `ChunkSize` matches the simulator `--chunk-size`.
5. Clear pending device commands so the server enters the FOTA state directly.

## Run with PowerShell

```powershell
$env:Protocol__AesKey = '676F6C64636172643030323530323533'

dotnet run --project WaterMeterServer.FotaSimulator -- `
  --meter-id 000000000001 `
  --host 127.0.0.1 `
  --port 502 `
  --chunk-size 256 `
  --scenario success
```

## Run with Command Prompt (cmd.exe)

```cmd
set "Protocol__AesKey=676F6C64636172643030323530323533"

dotnet run --project WaterMeterServer.FotaSimulator -- --meter-id 000000000001 --host 127.0.0.1 --port 502 --chunk-size 256 --timeout 120 --scenario success
```

Alternatively, pass the key directly without setting an environment variable:

```cmd
dotnet run --project WaterMeterServer.FotaSimulator -- --meter-id 000000000001 --host 127.0.0.1 --port 502 --chunk-size 256 --timeout 120 --scenario success --key 676F6C64636172643030323530323533
```

Supported scenarios:

- `success`
- `crc-retry`
- `resume`
- `download-failure`
- `install-failure`
- `read-command`
- `read-command-retry` (keeps the TCP session silent until the server retransmits the same read request after 30 seconds, then responds)
- `read-command-retry-late-response` (use `--timeout 180`; receives four total sends, rejects a fifth send or early TCP close during the following 36 seconds, then sends a late response; the E2E runner separately verifies server processing and unchanged Timeout status)
- `malformed-report`
- `handshake-failure`
- `sequence-failure`
- `duplicate-report`
- `invalid-object`

`handshake-failure` completes the TCP exchange only through the handshake and
expects the server's explicit `HandshakeFailure` response. It is intended for
testing unregistered or otherwise rejected meter identities.

`sequence-failure` first sends one accepted report, then sends one invalid
sequence and verifies the server's failure End Frame. Select the fault with
`--sequence-fault mid|session|frame` (default: `mid`): skip a MID, use a wrong
Session ID, or regress the frame number. The MID mode exercises the configured
policy that only the next MID is accepted within a session.

`duplicate-report` sends the same report bytes twice with the same MID and
frame number, then verifies that the server replays the exact cached response.
Queue one read command for the meter first so the connection remains active
after the initial report; otherwise the server may end the session instead of
servicing a duplicate.

`invalid-object` sends a correctly framed report containing a `70F2` object
with a 48-byte payload, then verifies the server ends the reporting session
normally. The server must ignore that object instead of persisting telemetry.

`malformed-report` completes the handshake, then sends an invalid report frame
and expects the server to stay silent or close the connection. Select the
fault with `--fault-mode crc|length|tail|padding` (default: `crc`). This is
useful with an isolated test server; the protocol test suite also checks each
fault against the server frame parser over loopback TCP.

For `read-command`, queue exactly one read command for the meter before starting
the simulator. The default object is `70DA` with response payload `01`. In the
isolated test Compose, first start PostgreSQL and WorkerService, submit a read
command for meter `000000000001` through the test API, then run the optional
simulator profile:

```sh
docker compose -p aria-sanjesh-mdm-test -f docker-compose.test.yml --profile simulator run --rm terminal-simulator
```

To change the response, pass hexadecimal `--object-id` and Base64
`--response-base64`, for example:

```cmd
dotnet run --project WaterMeterServer.FotaSimulator -- --meter-id 000000000001 --host 127.0.0.1 --port 502 --scenario read-command --object-id 70DA --response-base64 Ag==
```

The simulator builds and parses wire frames itself; it does not call the
server's `ProtocolBuilder` or `FrameParser`. The protocol test peer uses those
server components to verify the simulator's emitted response independently.

The `resume` scenario keeps the documented `4304H` acceptance value `0x01`
and starts its first `4306H` request at one chunk-size instead of offset zero.
The `reconnect-resume` scenario receives a `4307H` chunk and drops TCP before
acknowledging it, then reconnects. The server is expected to send `4307H`
directly at the last acknowledged offset; the simulator verifies that the
same chunk is resent, acknowledges it by requesting the next offset in
`4306H`, then reports download completion with `4304H` status `0x03`.
`success` and `crc-retry` report `4304H` status `0x05` after download to
exercise the implementation's installation-result path.


For TCP fragmentation testing, pass `--socket-write-chunk-size 2` to split every terminal frame into two-byte writes. An optional `--socket-write-delay-ms 1` inserts a delay between chunks; the default sends each frame in one write.
