# First Coding-Agent Task — Read-Only Repository and Environment Audit

This was the only task authorized at the initial discovery stage. It was an inspection task, not an implementation task. Phase 0 architecture work supersedes this initial-stage restriction; implementation still requires an owner-approved phase specification.

## Instructions

1. Read `AGENTS.md` and all documents under `docs/`.
2. Inspect the repository structure and Git status.
3. Do not create application source code.
4. Do not install, update, remove, download, or configure anything.
5. Do not run as administrator.
6. Do not pull or execute an Ollama model.
7. Do not modify Windows settings, PATH, environment variables, services, drivers, firewall, registry, or startup settings.
8. Do not inspect personal files outside the RIO project.
9. Do not expose secrets or unrelated environment variable values.

## Read-only checks

Where available, inspect:
- Windows version/build and edition.
- CPU model.
- Total/available RAM.
- GPU model, driver version, and dedicated VRAM.
- Free disk space for relevant drives.
- Git version and repository state.
- Ollama version.
- Whether the local Ollama endpoint/service responds.
- Installed Ollama model names and reported sizes.
- Whether NVIDIA tooling is available and what GPU it reports.
- Any obvious mismatch between owner-reported hardware and observed hardware.

Use safe read-only commands. If a check is unavailable, report it. Do not install a utility to obtain the information.

## Required output

Create no files unless the owner explicitly asks. Return a complete report in the chat with:
1. Repository inspection summary.
2. Environment facts and exact commands used.
3. Ollama status and model inventory.
4. GPU/driver status.
5. Disk-space observations.
6. Checks not possible and why.
7. Risks or compatibility observations, clearly labelled as observations rather than decisions.
8. Confirmation that no files, dependencies, or system settings were changed.

Do not recommend or download a model yet. Do not choose the technology stack. Do not begin implementation. Wait for the owner and architecture partner to review the report.
