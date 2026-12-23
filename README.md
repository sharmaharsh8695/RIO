# RIO

RIO is a persistent, proactive personal AI assistant runtime. It is intended to understand goals, plan work, use approved capabilities, preserve task continuity, monitor explicitly authorized sources, and communicate through replaceable text/voice interfaces. The interface is not RIO itself.

This repository starts as a **greenfield project**. Existing code from earlier experiments is not assumed to be reusable.

## Current project status

- Stage: Phase 1 implementation in progress; owner review and manual acceptance remain
- Runtime: Windows per-user .NET 10 Generic Host with SQLite persistence and named-pipe IPC
- Developer client: Separate named-pipe-only CLI; it is not the RIO product interface
- Model integration: Ollama adapter is present but disabled by default; no live inference is part of ordinary startup or tests
- Operating system: Windows 11 Home Single Language (audit observed build 26300)
- Hardware: Ryzen 7 7435HS, 16 GB-class RAM, NVIDIA RTX 2050 with 4 GB dedicated VRAM (audit facts; see `docs/TECH_STACK.md`)
- Ollama/model: Qwen3.5 4B reported by owner as downloaded to D:; exact model tag/digest not verified. Earlier audit inventory was empty at that time.
- Primary runtime decision: C#/.NET 10 LTS with .NET Generic Host; Phase 1 specification includes a developer-only named-pipe CLI test client, not a graphical interface.
- Budget constraint: Target software and model usage cost is ₹0. Free-tier limits, hardware limits, licensing, and availability must be verified rather than assumed.

## Start here

1. See `docs/DEVELOPMENT_STATUS.md` for implementation and acceptance state.
2. Read `docs/operations/PHASE_1_RUNBOOK.md` for safe build, test, host, and CLI instructions.
3. Review `docs/architecture/PHASE_1_SPECIFICATION.md` for the authoritative Phase 1 boundaries.

## Projects

`Rio.sln` contains the runtime contracts, Core, SQLite persistence, Ollama adapter, named-pipe transport, host, developer CLI, and three test projects. Dependency direction is documented in the Phase 1 runbook.

## Documentation authority

The documents in this repository are the project's source of truth. If a chat instruction, generated suggestion, or agent assumption conflicts with an approved project decision recorded here, stop and ask the owner rather than silently choosing one.

When an approved decision changes, update the relevant document and `docs/DECISIONS.md`.
