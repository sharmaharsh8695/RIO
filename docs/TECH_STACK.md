# RIO — Technology Stack and Environment Decisions

## 1. Current verified-by-owner statements

The project owner reports:
- Windows 11 Home.
- Ryzen 7 7000-series processor.
- 16 GB system RAM.
- NVIDIA RTX 2050 with 4 GB dedicated VRAM and shared GPU memory.
- Ollama is installed.
- It is not yet known whether any Ollama models are installed.

These are owner-provided environment details, not independently verified measurements.

## 2. Hard constraints

- Target ₹0 cost for software and model usage.
- Prefer local execution when feasible.
- Internet-dependent research is allowed when available.
- Offline operation is desirable for local diagnostics and local tasks.
- Avoid paid APIs and services unless the owner explicitly changes the budget requirement.
- Verify software license, model license, platform compatibility, maintenance status, and actual hardware requirements before selection.

## 3. Ollama status

Ollama is installed according to the owner, but its version, service status, available models, and GPU utilization are unknown.

Do not assume a model is installed.
Do not pull large models before checking available disk space and discussing the expected memory/performance trade-off.
Do not assume a model will fit entirely in 4 GB VRAM; some models may use system RAM or partial GPU offload, with performance implications.

The first environment audit should collect:
- Ollama version.
- Whether the local Ollama service responds.
- Installed model names and sizes.
- Available disk space on the intended model-storage drive.
- GPU model/driver information.
- Whether Ollama detects and uses the GPU.
- Current CPU/RAM/GPU usage at idle.
- Relevant Windows and runtime versions.

The audit must not install, update, remove, or download anything.

## 4. Technology selection policy

A technology is selected only after comparing:
1. Functional fit.
2. Windows compatibility.
3. Hardware/resource use.
4. Free availability and license.
5. Maintenance and security posture.
6. Documentation quality.
7. Integration complexity.
8. Offline capability.
9. Ability to replace it later.

Record each approved choice in `DECISIONS.md` with alternatives and rationale.

## 5. Current status

No implementation language, framework, database, model, UI framework, browser automation package, or voice package is approved yet.

This is intentional. Do not install a technology stack during the discovery stage.
