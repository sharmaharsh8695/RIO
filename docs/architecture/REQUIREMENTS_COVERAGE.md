# Phase 0 Requirements-to-Documentation Coverage

Status meanings: **Covered** = architecture/phase design specifies how to address it; this is not implementation evidence. **Deferred** = intentionally outside Phase 1. **Open** = requires owner/technical decision.

| Requirement group | Phase 0 coverage |
|---|---|
| REQ-INT-001–003 natural language, clarification, explanation | `FINAL_ARCHITECTURE.md` communication flow; Phase 1 typed text request and clarification proposal. Implementation deferred to Phase 1. |
| REQ-INT-004–005 voice / wake word | Voice client is later roadmap phase; wake-word deferred. |
| REQ-AGT-001–008 intent, plans, selection, task state, verification, bounded recovery | `FINAL_ARCHITECTURE.md` execution state machine and data flow; Phase 1 only proposes plans and cannot execute capabilities. |
| REQ-MEM-001–006 context, durable approved memory, retrieval, user control, credential separation | `FINAL_ARCHITECTURE.md` memory/continuity and security; persisted memory implementation begins Phase 3. |
| REQ-MEM-007 storage, retention, encryption, backup | SQLite proposed; retention, encryption and backup policy remain open; see unresolved decisions. |
| REQ-TOL-001–007 schemas, validation, authorization, audit, registry, extensibility, untrusted output | `FINAL_ARCHITECTURE.md` capability and policy contract; Phase 1 explicitly has no executable side-effecting tools. |
| REQ-TOL-008 research/install/integration of tools | Owner approval and reviewed onboarding required; automatic installation forbidden. Capability onboarding deferred. |
| REQ-KNW-001–004 research, sources, uncertainty, authorized documents | Later research/browser and Windows capability phases; source trust boundary is defined in blueprint. |
| REQ-KNW-005 RAG/indexing | Open; vector/RAG deferred until need and evaluation justify. |
| REQ-DEV-001–003 controlled adapters, diagnostics, approved file access | Integration boundary defined; later Windows capability phases. |
| REQ-DEV-004–005 Android and remote access | Deferred to Phase 8; authentication/device trust/revocation require dedicated design. |
| REQ-DEV-006 approval for system changes/install/destructive operations | R3/approval model in `FINAL_ARCHITECTURE.md`; no such capability in Phase 1. |
| REQ-PRX-001–004 explicit monitors, condition/action scope, controls, privacy | Proactive event pipeline in `FINAL_ARCHITECTURE.md`; implementation foundation Phase 4. |
| REQ-PRX-005 event sources, schedule, power/network, notifications | Internal scheduler is proposed; source-specific, power/network and channel choices remain open. |
| REQ-MOD-001–004 image, voice, generation, video/3D | Deferred to later capability phases; no hardware/license claims made. |
| REL-001, SEC-001–002, PRIV-001, MAINT-001, TEST-001, OBS-001, COST-001, PORT-001 | Cross-cutting invariants in blueprint and Phase 1 proposal; implementation/test evidence is not yet available. |

## Phase 1 acceptance coverage

The 15 acceptance criteria are in `docs/architecture/PHASE_1_SPECIFICATION.md` §9. They cover host/client separation, IPC scope and lifecycle, durable restart classification, provider replacement, error/cancel behavior, model non-authority, redaction, bounded reasoning, CLI IPC-only behavior and scope restrictions. No criterion is marked implemented or passed in Phase 0.

## Confirmed vs proposed vs open

- **Confirmed product requirements:** Persistent, proactive personal AI runtime; interfaces are channels; local-first/₹0 target; model is not authorization authority; user-configured sources and approvals.
- **Owner-designated model candidate:** Qwen3.5 4B through Ollama; exact artifact/runtime still unverified.
- **Proposed technical decisions:** .NET 10, SQLite, named pipes, per-user host, optional Task Scheduler restart, no UI in Phase 1; all pending owner review.
- **Deferred:** Side-effecting capabilities in Phase 1, broad monitoring, voice, GUI selection, browser/account automation, Android, remote, RAG, and media generation.
- **Open:** Exact dependency versions/licenses, data retention/encryption/backup, credential vault, Qwen artifact/license/performance, approval UX, process isolation, notification channels/quiet-hour exceptions, autostart timing/retry policy.
