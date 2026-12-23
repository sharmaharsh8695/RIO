# RIO — Engineering Roadmap

Dependency-oriented roadmap; no dates implied. RIO remains a persistent runtime, not an interface-centric application. Each phase needs owner-approved scope and acceptance criteria. Phase 1 proposal is `docs/architecture/PHASE_1_SPECIFICATION.md`.

> **Status note (2026-12-11).** The implemented "Phase 3" in this repository is the agent
> orchestration foundation described in `docs/architecture/PHASE_3_SPECIFICATION.md`: it covers
> the Phase 2 roadmap themes (typed plans, capability registry, validation, policy/approval,
> audit, verification) with an in-memory sandbox. It is complete subject to documented
> limitations. The roadmap entry "Phase 3 — Memory and continuity" below remains unstarted;
> the numbering here is historical and is not renumbered by this note.
>
> **Status note (2026-12-12).** Phase 4 architecture is locked in
> `docs/architecture/PHASE_4_SPECIFICATION.md` revision 1.0. That specification carries the
> unstarted memory/continuity theme and the proactive theme forward as one implementation phase
> with milestones M0–M6. No Phase 4 implementation has started and none is authorized by the
> specification alone; each milestone requires separate owner approval, beginning with M0. The
> historical phase labels below are retained until the owner explicitly renumbers them.

## Phase 0 — Foundation and architecture (blueprint proposed)

- Repository/documentation and read-only environment audit.
- Final component/runtime/model/proactivity/memory/security blueprint and technology proposals.

Exit: owner reviews blueprint and Phase 1 proposal; decisions explicitly approved or amended.

## Phase 1 — Persistent runtime foundation

- Unprivileged per-user host independent of clients, health and local IPC.
- Developer-only CLI test/diagnostic client using local IPC; no graphical UI.
- Durable task/checkpoint state and safe interruption classification.
- Provider interface and opt-in Ollama/Qwen3.5 4B integration.
- No side-effecting capabilities, Windows autostart/service setup, or automatic task resumption.

Exit: Phase 1 specification criteria pass; owner reviews manual results. Later phases must address optional Windows startup, persistent background operation after login, crash recovery, and safe continuation of eligible tasks. Consequential work with uncertain external outcomes is never blindly replayed.

## Phase 2 — Bounded agent execution and policy

- Typed plans, capability registry, validation, policy/approval, audit and verification.
- Define whether approved capabilities need separate processes/specialized workers and specify a versioned protocol if so.
- Safe non-side-effecting test capabilities; no unrestricted OS control.

Exit: model proposals cannot bypass deterministic authorization; safety tests pass. No arbitrary plugin loading or automatic code execution.

## Phase 3 — Memory and continuity

- **Status:** not started as a standalone roadmap phase. Its memory, retrieval, correction,
  export, deletion, retention and continuity scope is carried into the locked Phase 4
  specification as milestones M1–M3. The implemented "Phase 3" in this repository is the agent
  orchestration foundation, not this roadmap entry.
- Separate transcripts, tasks, project memory and user-approved durable memory.
- Retrieval, correction, export, deletion, retention and privacy controls.

Exit: continuity works across restarts with user control and no credential leakage. This exit is
now evaluated inside Phase 4 M1–M3, not as a separate implementation.

## Phase 4 — Proactive engine foundation

- **Status:** architecture locked by `docs/architecture/PHASE_4_SPECIFICATION.md` revision 1.0
  (2026-12-12); implementation not started and not authorized.
- **Milestone order:** M0 database and migration foundation; M1 memory, experience and artifact
  foundations; M2 retrieval and context; M3 continuity and recovery; M4 approval and capability
  scopes; M5 proactive-event foundation; M6 integration, verification and hardening.
- Durable memory with evidence and seven epistemic classes; task experience history; metadata-first
  artifact registry; embedding-independent retrieval and context budgets; continuity and safe
  recovery; durable approvals and narrow expiring scope grants.
- Internal scheduling/event envelope, explicit monitor management, relevance, prioritization,
  quiet hours, deduplication and notification policy, delivered to an inbox only.
- Add only specifically approved event-source adapters. No real Windows control, physical file
  deletion, external monitoring, autostart, remote access or unrestricted automation in Phase 4.

Exit: the Phase 4 acceptance criteria in the locked specification pass or have explicit
owner-approved exceptions, and the owner completes the manual checks. A configured monitor must
respect scope, pause controls, rate limits and approval.

## Phase 5 — Initial Windows capabilities

- Read-only system inspection.
- Approved file operations.
- Application/process discovery.
- Bounded command execution only if separately approved and safely constrained.

Exit: useful computer tasks work with explicit permission boundaries.

## Phase 6 — Research and browser workflows

- Search/source-grounded synthesis, browser design, session protection, external-side-effect approvals.

Exit: reliable multi-step research/browser work with source references and protected authentication.

## Phase 7 — Interaction clients and voice

- Separate chat/desktop client, speech-to-text/text-to-speech and conversation interaction.
- Wake-word only after privacy controls and feasibility review.

Exit: usable interactions remain clients of the independently running runtime.

## Phase 8 — Android and remote access

- Android companion, secure host communication, device identity/authentication/revocation and network security.

Exit: remote access without an unsafe exposed control surface.

## Phase 9 — Multimodal and extensibility

- Image/document analysis, image generation, media workflows, video/3D feasibility and controlled capability onboarding.

Exit: new capabilities are validated without destabilizing core runtime.

## Cross-phase requirement: proactivity

Proactive intelligence is foundational across the architecture. Phase 1 establishes persistent runtime/task continuity; Phase 4 adds the explicit event pipeline and monitor management. External event sources are added only with scoped authorization, pause/disable, quiet hours, prioritization and deduplication.

## Continuous requirements

Security, testing, documentation, observability, cost control, privacy and reliability apply to every phase. A phase does not exit merely because code compiles; acceptance criteria and owner manual checks must pass.

## Phase 3 completion and Phase 4 readiness (2026-12-12)

The orchestration foundation is complete for the implemented scope, subject to the limitations
in `docs/PHASE_3_IMPLEMENTATION_REPORT.md`: sandbox-only execution, no real Windows
capabilities, no proactive engine, no approval/resume interface, no automatic resume, and no
production-approved model.

The Phase 4 specification now resolves the sequencing question and defines the remaining
prerequisites. Status against the original 2026-12-11 list:

1. **Scope decision — resolved.** Memory, experience and artifacts precede retrieval, continuity
   and the proactive foundation in the locked M0–M6 order. The roadmap's historical "Phase 3 —
   Memory and continuity" theme is absorbed into Phase 4 M1–M3.
2. **Approval/resume design — specified, not implemented.** Durable approval requests, scope
   grants, expiry, single-use decisions and `awaiting_approval` are specified in M4; continuity
   and safe manual resume are specified in M3. Implementation requires milestone approval.
3. **Capability boundary — specified.** Phase 4 keeps sandbox and simulated capabilities only.
   The first real adapters remain a later, separately approved phase with explicit scopes and
   deterministic authorization outside the model.
4. **Model acceptance — still open and non-blocking.** Phase 4 must work with deterministic-only
   operation; no production model is selected, and embedding use is optional and disabled by
   default.
5. **Event-source and privacy policy — specified for the foundation.** Subscriptions, quiet hours,
   deduplication, rate limits, pause/disable, retention and audit are specified. Real external
   sources remain deferred to a separate approved capability review.
6. **Observability — specified.** Retrieval mode, budget usage, migration version, backup result,
   recovery decision and suppression reason are required diagnostics. Implementation evidence is
   still required per milestone.

**Next step:** independent review of `docs/architecture/PHASE_4_SPECIFICATION.md`, followed by an
explicit owner decision on M0 only. Do not implement Phase 4 code, event adapters, schema changes
or real capabilities until that approval is recorded. No database migration is authorized by the
specification or by this roadmap.
