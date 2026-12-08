# RIO — Development Status

Last updated: 2026-12-08

## Overall state

- Project: Greenfield restart
- Current stage: Documentation and environment discovery
- Application code: Not started
- Architecture: Conceptual baseline documented; detailed design pending
- Technology stack: Not selected
- Model: Not selected
- Ollama: Reported installed; service/version/models not yet audited
- Automated tests: Not applicable yet
- Manual tests: Environment audit pending

## Completed

- Product vision documented.
- Initial requirements catalogue documented.
- Technology-neutral architecture documented.
- Coding-agent rules documented.
- Implementation/reporting protocol documented.
- Memory, tool, security, and roadmap principles documented.

## Pending

1. Create the repository using the supplied folder layout.
2. Initialize Git.
3. Run the read-only environment audit.
4. Review the audit results and available local models.
5. Teach and confirm the foundational AI concepts needed for the architecture.
6. Approve the concrete technology stack.
7. Produce the detailed architecture and first implementation-phase master prompt.

## Current phase exit criteria

Do not begin application implementation until:
- The environment audit report is reviewed.
- The model/runtime approach is selected.
- The concrete stack is approved.
- The first phase has a complete master prompt and acceptance criteria.

## Known risks

- 4 GB dedicated VRAM limits local model size and multimodal workloads.
- 16 GB RAM is a constrained environment for running several heavy components simultaneously.
- Free cloud tiers may change limits or availability.
- Windows background execution, wake-word listening, and Android integration have platform-specific constraints.
- Video generation may be impractical locally on the current hardware.

Update this file after every approved implementation phase. Do not mark work complete based solely on generated code or an agent's assertion.
