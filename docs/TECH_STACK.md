# RIO — Technology Stack and Environment Decisions

**Decision status:** The Phase 1 implementation is authorized. This records the implemented stack; future phases remain subject to approval.

## Implemented Phase 1 package set

- Target framework: `net10.0` across all ten projects; SDK build observed with .NET SDK `10.0.301`.
- `Microsoft.Data.Sqlite` `10.0.15` (MIT).
- `Microsoft.Extensions.Hosting` `10.0.15` (MIT).
- `xunit` `2.9.3` (Apache-2.0), `xunit.runner.visualstudio` `3.1.5` (Apache-2.0), and `Microsoft.NET.Test.Sdk` `18.12.0` (MIT).
- Versions are centrally managed in `Directory.Packages.props`; `Microsoft.Extensions.Http` and third-party Ollama SDKs are not used.
- Ollama integration uses the .NET `HttpClient`; the runtime defaults to disabled model integration.

## 1. Environment facts and provenance

The owner reports Windows 11 Home, Ryzen 7 7000-series, 16 GB RAM, NVIDIA RTX 2050 with 4 GB dedicated VRAM, Ollama installed, and now Qwen3.5 4B downloaded with model storage on D:.

The read-only audit reported in chat observed Windows 11 Home Single Language build 26300, Ryzen 7 7435HS (8C/16T), 15.82 GB visible RAM (4.19 GB free at audit time), RTX 2050 (4 GB), NVIDIA-SMI 621.24, C: 35.67 GB free and D: 47.04 GB free. At that audit time `ollama list` and `/api/tags` showed no models. The newer Qwen3.5 4B statement is owner-provided and has not been independently re-verified. The `ollama --version` check started the local process. Do not conflate audit-time and current facts.

## 2. Constraints

- Target ₹0 software/model cost; local-first where feasible.
- Avoid paid APIs/services without explicit approval.
- Verify license, platform compatibility, maintenance, hardware requirements and version support before implementation.
- The 4 GB VRAM / 16 GB RAM environment requires headroom, conservative context/concurrency and measured opt-in inference; full GPU residency is not assumed.

## 3. Proposed technology baseline

| Concern | Proposal | Rationale / boundary |
|---|---|---|
| Core runtime | **Confirmed: C# / .NET 10 LTS, .NET Generic Host** | Primary runtime for persistent per-user process. Python is not part of the initial runtime. Verify installed SDK and target support before implementation. |
| Background operation | One unprivileged per-user process | Independent of clients, simpler and safer than a Windows service; no elevation. |
| Optional crash/login startup | Per-user Task Scheduler task, opt-in, no elevation, bounded restart | Better restart controls than Startup-folder shortcut. Not configured in Phase 1; exact settings need owner approval. |
| Windows integration | Narrow .NET/Win32 adapters behind contracts | Core does not depend on OS effects; add only approved capabilities. |
| Model | Owner-designated Qwen3.5 4B via existing Ollama | Local-first candidate; exact tag/digest, quantization, license and current availability still require verification. Never pull automatically. |
| Provider boundary | Provider-neutral `IModelProvider`; Ollama local HTTP adapter | Replacement without changing planner or capabilities; no other provider enabled by default. |
| Local IPC | Windows named pipes with current-user ACL | No unnecessary TCP listener; strictly typed/versioned bounded protocol. |
| Persistence | SQLite through Microsoft.Data.Sqlite in per-user data directory | Transactional checkpoints without a database service. Require restrictive ACL and backup/retention design. |
| Logs | Microsoft.Extensions.Logging structured logs | Framework integration, redaction and no added logging package initially. |
| Tests | xUnit | Familiar .NET unit/integration test support; pin only after approval/compatibility verification. |
| Interaction | No UI dependency in Phase 1; later separate WPF client is an option | UI is replaceable and never the runtime identity. WPF selected only as a proposed Windows-native option, not a Phase 1 commitment. |
| Voice | Deferred; evaluate Windows-provided speech APIs first, with local Whisper/Piper-class alternatives only after accuracy, offline behaviour, latency, license and resource tests | No always-listening/wake-word in early phases; no voice package selected or approved. |
| Packaging | Framework-dependent local deployment initially; self-contained packaging evaluated later | Avoid premature installer/startup configuration and unnecessary runtime duplication. |

## 4. Alternatives considered

- **Python:** not part of the initial runtime and no hybrid runtime is introduced. A Python or other-language specialized worker may be considered later only as a separate process behind an explicitly defined, versioned interface; runtime policy remains authoritative.
- **Node.js/TypeScript:** viable local runtime with broad packages, but proposed .NET has more direct Windows host/IPC integration and a unified typed stack.
- **Windows service:** rejected for initial single-user runtime because it adds privilege and operational complexity; services are not required for interactive-user background work.
- **SQLite versus server database:** SQLite avoids another long-running service and fits single-user local state; multi-user/networked access is not currently required.
- **Named pipes versus loopback HTTP:** named pipes provide a local-only Windows transport without a port; a future cross-platform or remote boundary may justify a different transport.
- **WPF versus web UI/desktop wrapper:** WPF is a possible native client; no interface framework is needed in initial runtime work. A web UI is not the product and must not host core state/runtime.
- **Voice options:** OS-provided speech APIs may reduce installation/resource cost but can vary by Windows availability and language. Local recognition/synthesis can improve offline control but consumes resources and requires license/quality verification. Defer selection until a voice phase.
- **Vector DB/RAG:** deferred until retrieval requirements and evaluations justify indexing; do not add a database now.

## 5. Unselected / unresolved

Exact package versions/licenses, SQLite retention/encryption/backup approach, model artifact identity/license, credential vault, process isolation for high-risk adapters, UI framework, voice stack, browser automation, notification channels, Android, remote access, worker protocol details and packaging remain unresolved. Record approvals and alternatives in `DECISIONS.md`.
