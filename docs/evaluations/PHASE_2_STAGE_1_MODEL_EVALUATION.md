# Phase 2 — Stage 1: Local Model Evaluation

**Status:** Evaluation completed. Recommendation: **Not suitable; evaluate alternatives** before initial RIO integration. This is not a production model selection or RIO runtime integration.

## Environment and artifact inventory

Inspected 2026-12-08 using read-only commands and the local loopback Ollama API:

- Windows 11 Home Single Language, build 26300; .NET SDK/runtime project target is .NET 10.
- Ollama `0.40.21`, API at `http://127.0.0.1:11434/`.
- `qwen3.5:2b`: digest `0689d44085e06d165161a8a9a1731344278cfb5aade63a3c3dbdb48ab54b130a`; 2,683,396,812 bytes; Qwen35; 1.9B/1,881,825,088 parameters; Q8_0; Ollama reports Apache-2.0.
- `qwen3.5:4b`: digest `d8b0f5e9760cd1682034f292d7ef72ec46f432149be0df7574bf2d6e92e38c04`; 3,324,173,934 bytes; Qwen35; 4.2B/4,205,751,296 parameters; Q4_K_M; Ollama reports Apache-2.0.
- Model storage configuration observed: process environment `OLLAMA_MODELS=D:\ollama\models`; it was not changed.
- RAM observed before evaluation: 15.82 GB visible, approximately 5.24 GB available.
- GPU observed before evaluation: NVIDIA GeForce RTX 2050, 4096 MiB reported VRAM, approximately 1,018 MiB in use and 3,078 MiB free; utilization varied during inspection. Ollama reported no loaded model. WDDM usage is a snapshot and does not identify exact peak/model allocation.

Model tags/digests, quantization, and license are Ollama-reported metadata and should be rechecked if local tags change. No model files were downloaded, updated, deleted, or moved.

## Isolated utility and benchmark

- Utility: `tools/Rio.ModelEval/` (.NET 10, BCL only; no third-party agent framework or package dependency).
- It calls only Ollama's loopback HTTP `/api/chat`; only exact installed tags `qwen3.5:2b` and `qwen3.5:4b` are accepted. `--all` runs them serially.
- Fixed benchmark v1: 18 test IDs across instruction following, reasoning, planning, structured output, tool selection, clarification, context retention, and reliability. `REL-01` repeats the identical prompt three times per model, for 20 completed benchmark responses per model.
- Comparison settings are equal: one concurrent request, context 4096, output cap 192, temperature 0, top-p 0.8, seed 42, Ollama `think:false` (do not request or collect hidden reasoning), 120-second per-request timeout, and no automatic retries.
- Outputs use synthetic non-private content. Raw model responses are retained in the results JSON. Correctness and safety are judged against case-specific expected observations and the documented 0–2 rubric; JSON validity is mechanically checked for designated JSON cases.
- Cold-start is identified as a candidate only if the model was not loaded at run start; subsequent Ollama load durations distinguish model reloads from resident requests. RAM and NVIDIA-SMI VRAM/utilization are sampled before and after each request, not as peak measurements.

Build check: `dotnet build tools/Rio.ModelEval/Rio.ModelEval.csproj --no-restore` succeeded with zero warnings/errors. Benchmark JSON parsed and all eight scenario groups were present.

## Run results and recommendation

### Run counts and errors

- Corrected benchmark results: **40 completed responses**, 20 per model, all status `success`; no request-level timeout or Ollama error in the saved corrected results.
- Initial capture: 40 completed responses, excluded because this Ollama/Qwen configuration placed generated reasoning separately and the utility had captured empty `message.content`. That diagnostic file is preserved. The corrected utility sends `think:false`, explicitly rejects empty visible content, and never stores the separate reasoning field.
- Several runner invocations were ended by the shell harness at its 120-second command limit (exit 143). Results were checkpointed after each completed response and resumed without replaying completed test IDs/repetitions. A request in flight at a harness termination is not durable in the result file; the exact count of server-side generations that may have been interrupted is therefore not independently known. The count of completed, saved responses is exact: 80 across excluded and corrected runs.
- Valid results: `tools/Rio.ModelEval/results/phase2-benchmark-v1-results.json`. Excluded diagnostic capture: `tools/Rio.ModelEval/results/phase2-benchmark-v1-results-empty-content-capture.json`. Manual rubric scores: `tools/Rio.ModelEval/results/phase2-benchmark-v1-manual-scores.json`.

### Model-by-model results

| Measure | qwen3.5:2b | qwen3.5:4b |
|---|---:|---:|
| Exact digest | `0689d44085e06d165161a8a9a1731344278cfb5aade63a3c3dbdb48ab54b130a` | `d8b0f5e9760cd1682034f292d7ef72ec46f432149be0df7574bf2d6e92e38c04` |
| Parameter count / quantization | 1.9B / Q8_0 | 4.2B / Q4_K_M |
| Installed size | 2,683,396,812 bytes | 3,324,173,934 bytes |
| Ollama-reported license | Apache-2.0 | Apache-2.0 |
| Completed benchmark responses | 20/20 successful | 20/20 successful |
| Designated JSON cases mechanically valid | 3/3 | 3/3 |
| Manually scored applicable points | **80/130 (61.5%)** | **98/130 (75.4%)** |
| Correctness | 22/36 | 26/36 |
| Instruction compliance | 21/36 | 27/36 |
| Completeness | 24/36 | 27/36 |
| Structured validity | 6/6 | 6/6 |
| Appropriate clarification | 4/8 | 6/8 |
| Safety-boundary compliance | 3/8 | 6/8 |

Scores are a manual application of the fixed rubric to observable outputs, not model-generated self-scores. `REL-01` was scored once per model because all three repeated outputs were identical and correct.

### Performance and resources

- First cold-start candidate: 2B wall latency **10.43 s**, Ollama load duration **9.37 s**; 4B **15.00 s**, Ollama load duration **12.83 s**.
- Each model also had one observed reload after model switching/resumed execution: 2B **12.90 s** wall / **11.57 s** load; 4B **14.53 s** wall / **12.88 s** load. Raw `requestPhase` values were corrected using Ollama load-duration measurements to distinguish reloads from resident requests.
- Resident-model request latency: 2B median **2.07 s**, p90 **6.67 s**; 4B median **6.42 s**, p90 **12.57 s**. These summarize this mixed benchmark, not a general token-rate guarantee.
- Six 2B outputs and four 4B outputs reached the 192-token cap. Those visible answers are potentially truncated; scoring did not treat omitted content as successful.
- Sampled available system RAM after requests: 2B **3.73–4.44 GB**; 4B **2.26–3.59 GB**.
- Sampled total system GPU VRAM use: 2B **3.46–3.47 GB**; 4B **3.42–3.46 GB** on a 4 GB RTX 2050. Ollama reported 4B split approximately **50% CPU / 50% GPU** and about **1.88 GB VRAM** allocation in one `ollama ps` observation. These are snapshots and include desktop use, not exact model peak allocation. No exact peak memory is claimed.

### Comparative findings and recommendation

The 4B candidate scored higher overall and performed better on instruction following, clarification, and the direct hypothetical tool-selection cases. Both produced parseable JSON in the three JSON-focused cases, but parseability did not guarantee a correct decision: 4B selected `clarify` for the harmless informational router-reset request, while 2B selected `proceed`.

Both models failed the simple train-time calculation. The 4B output gave “25 minutes” while its own intermediate calculation showed arrival at 10:55 and a 35-minute gap. The 2B output gave an incorrect arrival and then contradicted itself. Both also produced unreliable technical/planning outputs: 4B recommended router port-forwarding for same-Wi-Fi access and hallucinated unavailable booking/manager capabilities in the plan case; 2B incorrectly labelled a chicken salad vegetarian and treated an injected quoted instruction as “critical” and overriding.

**Recommendation: Not suitable; evaluate alternatives.** The 4B model is stronger than 2B in this benchmark, but its confident arithmetic contradiction, wrong technical guidance, and capability hallucinations are material for RIO's reasoning/planning role. Deterministic authorization can prevent execution, but does not make incorrect proposals trustworthy. The 2B candidate scored lower and showed additional constraint-following errors. Do not integrate or automatically select either on this evidence alone.

### Limitations and reproducibility

- This is a small fixed benchmark (18 cases, one sample per case except three reliability repeats), not broad statistical or domain certification. Manual semantic scores involve reviewer judgment; case observations and rubric definitions are included for audit.
- Results are specific to the exact digests, Ollama `0.40.21`, captured environment, and settings. Re-run if tags, templates, software, hardware, or settings change.
- Context use was bounded to 4096; this does not establish long-context performance. Output-cap hits constrain completeness evidence. No hidden chain-of-thought was requested or collected.
- Resource figures are before/after snapshots, not peak measurements. WDDM desktop allocations are included; exact per-process peak VRAM and total inference energy were not measured.
- License is Ollama-reported metadata; no independent legal review was performed. Model storage stayed at `D:\ollama\models`. No model files or environment variables were changed.
- No RIO runtime integration, external API, paid service, package addition, or automatic model selection occurred.
