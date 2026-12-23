# Phase 1 Build, Run, and Test

## Project boundaries

- `Rio.Contracts`: IPC and model-provider DTOs/interfaces; no adapter dependencies.
- `Rio.Core`: state machine and bounded reasoning validation; references Contracts only.
- `Rio.Persistence`: SQLite implementation and per-user database path.
- `Rio.Providers.Ollama`: bounded loopback HTTP adapter; depends on Contracts/Core.
- `Rio.Transport.NamedPipes`: framing, current-user pipe server/client.
- `Rio.Runtime`: Generic Host composition root, worker, database initialization, health and operation handling.
- `Rio.DevCli`: diagnostic named-pipe client only.

The Core has no SQLite, Ollama, pipe, or operating-system implementation reference. There are no capabilities to execute.

## Build and automated tests

From the repository root, with the .NET 10 SDK:

```powershell
dotnet restore Rio.sln
dotnet build Rio.sln --no-restore
dotnet test Rio.sln --no-restore
```

Packages are centrally pinned in `Directory.Packages.props`. Current approved direct package versions are:

| Package | Version | License |
|---|---:|---|
| Microsoft.Data.Sqlite | 10.0.15 | MIT |
| Microsoft.Extensions.Hosting | 10.0.15 | MIT |
| xunit | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.5 | Apache-2.0 |
| Microsoft.NET.Test.Sdk | 18.12.0 | MIT |

The test SDK and runner are test infrastructure only. No global tool, workload, or system-level package was installed.

## Run the host and CLI

Start a host in one terminal:

```powershell
dotnet run --project src/Rio.Runtime
```

The host runs as the current standard user. It does not elevate, install a service, configure startup, or launch itself from the CLI. Default database location:

```text
%LOCALAPPDATA%\RIO\state.db
```

To isolate a manual test database, set a process-local variable in the host terminal before starting it (do not set a machine/user-wide environment variable):

```powershell
$env:RIO_DATABASE_PATH = Join-Path $env:TEMP "rio-phase1-manual\state.db"
dotnet run --project src/Rio.Runtime
```

From another terminal:

```powershell
dotnet run --project tools/Rio.DevCli -- health
dotnet run --project tools/Rio.DevCli -- submit "Please outline a benign informational plan."
dotnet run --project tools/Rio.DevCli -- get <task-id>
dotnet run --project tools/Rio.DevCli -- cancel <task-id>
```

Copy the `taskId` printed by submit into the get/cancel commands. Submit also prints its idempotency key; a retry after an uncertain acknowledgement must use the same text and same key (the CLI supports `--submission-id <id>`).

Expected default health: storage ready; model provider `not_checked`. The Ollama adapter is disabled in `src/Rio.Runtime/appsettings.json`. With it disabled, accepted tasks finish as `failed` with a sanitized `provider_unavailable` error. This verifies the host does not require Ollama; it does not prove model quality or successful inference.

### Full-host graceful shutdown and persistence verification

**Owner-verified manually:** the actual foreground runtime was started, health checked through the developer CLI, a task submitted and retrieved, Ctrl+C delivered to the runtime, and the host restarted using the same database. The task's previous `provider_unavailable` result remained retrievable afterward. Task ID: `6a85c7b494f4404988d3f3437cd7d059`. No live inference was performed.

For reproducibility, use a disposable database and the default disabled provider:

1. In Terminal A, set a process-local database path and start the actual host in the foreground:
   ```powershell
   $db = Join-Path $env:TEMP "rio-ctrlc-check\state.db"
   $env:RIO_DATABASE_PATH = $db
   dotnet run --project src/Rio.Runtime
   ```
2. In Terminal B, submit a benign request and record the task ID:
   ```powershell
   dotnet run --project tools/Rio.DevCli -- submit "Please outline a benign informational plan." --submission-id "ctrlc-check"
   ```
   With the default disabled provider the task may quickly reach `failed/provider_unavailable`; no model is called.
3. Return to Terminal A and press **Ctrl+C once**. Wait for `dotnet run` to return to the prompt and confirm its exit code is zero (`$LASTEXITCODE`).
4. Start the same command again in Terminal A using the same `$db`. Successful startup and health demonstrate that the prior process released its runtime lock and SQLite resources. In Terminal B, run `get <task-id>` and confirm the previous task result remains available. For a queued/running/cancel-requested task, startup recovery reports it as `interrupted`, never as queued/running.
5. Stop the second host with Ctrl+C. Do not force-kill it for this check.

The integration test `RuntimeProcessRecoveryTests.ProcessRestartClassifiesInFlightTaskAndDoesNotResumeIt` separately demonstrates interrupted-work classification and no replay with a local blocking fake HTTP endpoint, but uses forced process termination. Automated delivery of Ctrl+C to the full host is not currently reliable in this test harness; graceful full-host shutdown is manually verified above, not automated.

## IPC and security notes

- Pipe name: `rio-runtime-v1`; one length-prefixed request and response per connection.
- Framing: exactly one request frame is handled per connection; the server sends one response and closes it. Four-byte little-endian length, strict UTF-8 JSON, 65,536-byte maximum. Immediately observable trailing bytes are rejected, but delayed extra writes are not waited for or claimed to be detected; extra data is never treated as a second request.
- Pipe server uses `PipeOptions.CurrentUserOnly`; this does not isolate the runtime from same-user processes.
- Cross-account denial has not been tested because no separate authorized Windows account was available.
- The CLI only connects to the pipe. It has no model-provider reference and cannot launch/configure the host.
- At most 32 queued/running/cancel-requested tasks are accepted; further new submissions receive retryable `runtime_unavailable`. An idempotent retry for an already accepted submission still returns its original task.
- The Ollama endpoint must be loopback HTTP. Live integration remains disabled pending a separately approved smoke-test stage.
- Logs record event types, correlation/request identifiers where available, and error types; user text/model content and secrets are not logged.
- Database directory and file ACLs are checked at startup: the current user must have Full Control, and broad principals (Everyone, Authenticated Users, Users, Guests, Interactive) must not have allow-write rights. Unsafe ACLs cause startup to fail; the application does not rewrite existing ACLs. Windows ACL integration tests inspect the test database directory and file.
- Database retention/deletion is currently manual. Do not delete the database while the host is running.
- Accepted submitted text is retained in the Messages table so work survives a client disconnect. Before persistence, a local conservative detector rejects common private-key blocks, bearer tokens, API-key/token formats, password/credential assignments, and common cloud access-key formats with a sanitized error. This pattern detector has both false negatives and possible false positives; it is not a general secret scanner and cannot guarantee recognition of arbitrary secrets. Avoid submitting secrets even when screening is enabled. Rejected text is not logged, echoed, persisted, or reserved as an idempotency key.

## Troubleshooting

- `runtime_unavailable`: start the host manually and retry; the CLI never starts it.
- `unsupported_version`, `invalid_request`, or `request_too_large`: use this build's client and stay within the documented UTF-8 byte limits.
- Startup says another runtime is active: check whether a RIO runtime process is intentionally running; do not remove the mutex or database.
- Startup refuses an unversioned database containing objects or a newer schema: it preserves the file and exits rather than overwriting it.
- Storage errors: check per-user Local Application Data availability and free disk space. No automatic database repair or deletion is performed.

Do not enable `Ollama:Enabled` or run a live model smoke test until the owner authorizes that separate stage and confirms the exact local artifact.
