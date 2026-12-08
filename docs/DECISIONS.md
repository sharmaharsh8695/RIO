# RIO — Architecture Decision Record Index

Record approved decisions here. Proposed decisions must be labelled **PROPOSED** and must not be treated as approved.

## D-001 — Greenfield restart

- Status: APPROVED
- Date: 2026-12-08
- Decision: Start RIO in a new repository. Do not assume previous RIO code is reusable.
- Rationale: Establish a controlled, documented foundation.
- Consequence: Initial work focuses on documentation and environment discovery, not feature implementation.

## D-002 — Zero-cost target

- Status: APPROVED
- Date: 2026-12-08
- Decision: Target ₹0 software and model usage cost.
- Rationale: Project owner's explicit constraint.
- Consequence: Verify licenses, local hardware feasibility, and free-tier limits. Do not silently add paid services.

## D-003 — Windows-first development, future multi-device design

- Status: APPROVED
- Date: 2026-12-08
- Decision: Begin development on Windows 11 while keeping future Android and secure remote access in mind.
- Rationale: Owner's current primary development environment is Windows; phone access is a future goal.
- Consequence: Do not implement Android or remote access in the initial discovery phase.

## D-004 — Architecture and scope authority

- Status: APPROVED
- Date: 2026-12-08
- Decision: The project owner approves product/security decisions; the architecture partner defines phase specifications; coding agents implement only approved scope.
- Rationale: Avoid uncontrolled scope expansion and architecture drift.
- Consequence: Coding agents must report recommendations separately and must not silently change approved design.

## D-005 — Ollama environment audit before model selection

- Status: APPROVED
- Date: 2026-12-08
- Decision: Audit the existing Ollama installation and available hardware before selecting or downloading a model.
- Rationale: Model choice must reflect actual resources and avoid unnecessary downloads.
- Consequence: First coding-agent task is read-only environment discovery.

## How to add a decision

For each decision include:
- ID and date.
- Status: PROPOSED / APPROVED / SUPERSEDED.
- Context/problem.
- Decision.
- Alternatives considered.
- Rationale and trade-offs.
- Consequences.
