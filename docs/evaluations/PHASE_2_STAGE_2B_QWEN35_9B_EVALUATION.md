# Phase 2 — Stage 2B: Qwen3.5 9B Staged Hardware Evaluation

**Status:** Download and integrity verification completed. Both staged trials — 8,192-token and 4,096-token context — **stopped at the 2 GB available-RAM safety floor** after their first test. The remaining four staged tests were not run in either trial. **Recommendation: reject Qwen3.5 9B Q4_K_M for this hardware.** This is not a full benchmark and not a model selection.

## Environment

- Windows 11 Home Single Language; Ollama `0.40.21` at `http://127.0.0.1:11434/`.
- Model store: `D:\ollama\models`, confirmed from the running server process's own environment (`OLLAMA_MODELS`), not from user/machine configuration.
- GPU: NVIDIA GeForce RTX 2050, 4,096 MiB reported VRAM.
- System RAM: 15.82 GB visible.
- One `ollama.exe serve` process and one listener on port 11434 during both trials; no `ollama app.exe`, no second server.

## Preflight identity (registry vs local, digest types kept separate)

Verified against `registry.ollama.ai/v2/library/qwen3.5` before download.

| Item | Value |
|---|---|
| Official tag | `qwen3.5:9b` (manifest request HTTP 200) |
| Registry manifest digest | `sha256:56671c2ab9385f9cfcb404638e32cd62d88e3501d44822208363c010179a3c90` (1,088 B) |
| Config blob digest / size | `sha256:08f9698c1116d2ba3d2c1751f6e98919823e13bb28ff5eb7451c7bc9b40907c5` / 177 B |
| Config metadata | `model_family qwen35`, `model_type 9.0B`, `file_type Q4_K_M`, renderer/parser `qwen3.5`, `requires 0.30.0` |
| Model weight digest / size | `sha256:02d45dc1cf451ba2475ac33b301c2dd8f985abe4c182ce04a1f2f5bf0260278d` / 5,629,109,120 B |
| Vision projector digest / size | `sha256:f836f08f921193f4d6b6a6952dba0a6fb116759d26a757bcb395d570d73976ca` / 921,704,832 B |
| Template / license / params | 13 B / 11,343 B / 65 B |
| Total download | 6,550,825,373 B (6.551 GB) |

Note on digest types: the local file `manifests\registry.ollama.ai\library\qwen3.5\9b` is **Ollama's wrapper manifest** (1,407 B, SHA-256 `85879493…`). It embeds the registry manifest above as a layer, plus a manifest list (`sha256:fdf5fd4c…`, 470 B). The registry manifest digest `56671c2a…` is the value reported by `/api/tags` for this tag. A raw hash of the wrapper file therefore differs by design and is not an integrity failure; the embedded registry manifest was byte-compared against the fetched registry bytes and matched exactly.

## Download

- Preflight space: D: free 49.97 GB (46.5 GiB). Post-download: 43.42 GB.
- `ollama pull qwen3.5:9b` against the existing D:-configured server: exit code 0, `success`.
- Only `qwen3.5:9b` was requested. No other download, update, environment change, or system configuration change occurred.
- Existing `qwen3.5:2b`, `qwen3.5:4b`, and `qwen2.5:3b` remained present throughout.

### Post-download verification

| Object | Bytes | Size match | SHA-256 match |
|---|---:|---|---|
| Model weights | 5,629,109,120 | yes | yes |
| Vision projector | 921,704,832 | yes | yes |
| Config | 177 | yes | yes |
| Template | 13 | yes | yes |
| License | 11,343 | yes | yes |
| Params | 65 | yes | yes |
| Manifest list | 470 | yes | yes |
| Embedded registry manifest | 1,088 | yes | yes |

`/api/tags` reports `qwen3.5:9b`, size 6,550,825,550 B, quantization `Q4_K_M`, family `qwen35`, parameters `9.0B`, format `gguf`. `/api/show` reports capabilities `completion,vision,tools,thinking`.

## Staged test method

- Explicit context per trial (8,192 first, then 4,096); `keep_alive = 15m`; `think:false`; temperature 0, top-p 0.8, seed 42.
- Streaming `/api/chat`; time-to-first-token measured at the first non-empty visible content or tool-call chunk.
- RAM, Ollama server working set and available commit sampled every 400 ms from a native sampling thread; VRAM sampled from `nvidia-smi` at approximately 2 s intervals inside the stream loop.
- Hard stop conditions enforced in the harness: available RAM below 2 GiB before or during a test; request error; HTTP failure.

## Trial 1 — 8,192 context (stopped)

Only the first test completed before the stop condition fired.

| Measure | simple_reasoning |
|---|---|
| Prompt | Bat-and-ball; amount only |
| Response | `0.05` (correct) |
| Load duration | 20,674.8 ms |
| Wall time | 22,606 ms |
| Time to first token | 22,226 ms (includes load) |
| Prompt tokens / time | 51 / 1,227.9 ms (≈41.5 tok/s prompt processing) |
| Generated tokens / time | 5 / 516.3 ms (**9.68 tok/s** generation) |
| Available RAM before | 5.89 GB |
| Minimum available RAM | **1.17 GB** |
| System-wide used RAM at peak | 14.65 GB |
| Ollama server process working set, peak | 0.21 GB (the model runner is a separate child process) |
| System-wide VRAM peak / baseline | 3,610 MiB / ≈1,050 MiB of 4,096 MiB |
| Ollama-reported loaded size / VRAM | 6,398,651,921 B / 1,683,803,339 B |
| Offload split | **≈26% GPU / ≈74% CPU** |

**Outcome:** stopped by the RAM rule; remaining tests not run.

## Trial 2 — 4,096 context, final (stopped)

Fresh preconditions: no model loaded; available RAM 6.23 GB; system VRAM 1,117 MiB used / 2,846 MiB free.

| Measure | simple_reasoning |
|---|---|
| Prompt | Bat-and-ball; amount only |
| Response | `0.05` (correct) |
| Load duration | 18,936.8 ms |
| Wall time | 20,792 ms |
| Time to first token | 20,378 ms (includes load) |
| Prompt tokens / time | 51 / 1,200.6 ms (≈42.5 tok/s prompt processing) |
| Generated tokens / time | 5 / 529.9 ms (**9.44 tok/s** generation) |
| Available RAM before | 6.36 GB |
| Minimum available RAM | **1.37 GB** |
| Minimum available commit | **0.18 GB** |
| System-wide used RAM at peak | 14.45 GB |
| Ollama server process working set, peak | 0.24 GB |
| System-wide VRAM peak | 3,638 MiB of 4,096 MiB |
| Ollama-reported loaded size / VRAM | 6,254,997,009 B / 1,661,783,243 B |
| Reported context length | 4096 |
| Offload split | **≈26.6% GPU / ≈73.4% CPU** |

**Outcome:** stopped by the RAM rule (1.37 GB available, below the 2 GB floor) with extremely low commit headroom (0.18 GB). Remaining tests not run.

### 8K vs 4K

Halving the context from 8,192 to 4,096 reduced the loaded footprint only from 6.40 GB to 6.25 GB and improved minimum available RAM from 1.17 GB to 1.37 GB. The 4K configuration still violates the 2 GB floor and leaves almost no commit headroom, indicating paging pressure rather than headroom.

## Tests not run

Because the stop condition was met in both trials, these approved staged tests were **not executed**: multi-step reasoning, structured JSON generation, tool-call formatting, instruction following. No measurements exist for them and none are estimated here.

## Post-test cleanup

- After each trial the model was unloaded with `keep_alive: 0` (not deleted; files unchanged).
- After the 4K trial: 0 models loaded, 6.55 GB available RAM, 1,092 MiB system VRAM use.
- All four tags remain installed in `D:\ollama\models`.

## Interpretation and recommendation

At both contexts the model loads with only about a quarter resident in the 4 GB RTX 2050, leaving roughly three quarters on CPU. Neither trial completed more than one short request, and neither could be sustained within the project's 2 GB available-RAM safety rule.

The 4K trial was the final permitted configuration, and it still left 1.37 GB available with 0.18 GB commit headroom. On this hardware the 9B Q4_K_M model cannot be run under the approved safety floor.

**Recommendation: reject Qwen3.5 9B Q4_K_M for RIO on this hardware.** This conclusion is about operational viability on this machine, not about the model's reasoning quality, JSON reliability, tool-calling, or instruction following — those tests never ran. Smaller already-installed candidates (`qwen3.5:4b`, `qwen3.5:2b`, `qwen2.5:3b`) remain available for future evaluation under separate approval.

## Limitations

- Each trial completed one test with five generated tokens; tok/s and TTFT are single-sample, and TTFT includes cold load.
- RAM/VRAM figures are system-wide snapshots sampled at 400 ms/2 s, not per-process peaks. The Ollama runner is a separate child process and is not included in the server working-set figure.
- The model was loaded once per trial; no reload or repeated-run variance was measured.
- WDDM desktop allocations are included in VRAM readings.
- Available commit is a proxy for paging pressure, not a direct page-fault measurement.
- Results are specific to these digests, Ollama `0.40.21`, this hardware and these settings.
- No full benchmark, no RIO runtime integration, no automatic model selection, and no changes to existing benchmark questions or Stage 1 results.

## Compliance

- Downloaded only `qwen3.5:9b`; no Granite, Gemma, or other model; no other quantization.
- No model deletion or update; no Ollama upgrade; no environment-variable, Windows, virtual-memory, or GPU configuration change.
- No RIO runtime code changes; no Git commit or push; uncommitted work preserved.
- Both trials stopped at the first safety violation; the model was unloaded after each.
