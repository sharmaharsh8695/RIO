# RIO — Initial Environment Audit

## Purpose

Collect facts about the existing Windows development environment and Ollama installation before choosing models, frameworks, or dependencies.

This audit must be read-only. It must not install, update, remove, download, or configure software.

## Owner-reported baseline at initial audit

- Windows 11 Home.
- Ryzen 7 7000-series CPU.
- 16 GB RAM.
- NVIDIA RTX 2050, 4 GB dedicated VRAM.
- Ollama installed.
- Model inventory was unknown at the time; a later owner instruction reports Qwen3.5 4B downloaded with model storage on D:. This newer report has not been independently rechecked.

See `docs/TECH_STACK.md` for observed audit facts and provenance. Do not interpret the initial audit as a current inventory.

## Audit checklist

- [ ] Windows edition and version/build.
- [ ] CPU model.
- [ ] Total and available RAM.
- [ ] GPU model and driver version.
- [ ] Dedicated GPU memory.
- [ ] Free disk space on relevant drives.
- [ ] Git version and repository status.
- [ ] Installed language runtimes only if relevant.
- [ ] Ollama version.
- [ ] Ollama service/endpoint availability.
- [ ] Installed Ollama model names and sizes.
- [ ] GPU visibility/usage by Ollama, if a model can be safely inspected without downloading or running a new model.
- [ ] Existing environment variables relevant to Ollama, with secret values redacted.

## Safety constraints

- Do not pull or run a model.
- Do not change the Ollama model storage path.
- Do not edit PATH or environment variables.
- Do not install/update drivers or software.
- Do not run commands as administrator.
- Do not print tokens, credentials, or unrelated environment variable values.
- If a command is unavailable, report it rather than installing a replacement.

## Required report

Return exact commands executed, sanitized outputs, unavailable checks, and any uncertainty. Distinguish directly observed facts from owner-reported details.
