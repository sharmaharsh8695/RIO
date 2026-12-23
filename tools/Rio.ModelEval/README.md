# RIO isolated model evaluation

This .NET 10 console utility calls only the explicitly selected, local Ollama HTTP endpoint. It is not referenced by `Rio.Core`, `Rio.Runtime`, or the RIO solution runtime composition. It never pulls models and has no retry loop.

## Run

From the repository root:

```powershell
dotnet run --project tools/Rio.ModelEval -- --model qwen3.5:2b
dotnet run --project tools/Rio.ModelEval -- --model qwen3.5:4b
# Or run both serially with the same versioned benchmark:
dotnet run --project tools/Rio.ModelEval -- --all
# Resume an interrupted results file without repeating completed cases:
dotnet run --project tools/Rio.ModelEval -- --all --resume --output tools/Rio.ModelEval/results/phase2-benchmark-v1-results.json
```

The default endpoint is `http://127.0.0.1:11434/`; non-loopback or non-HTTP endpoints are rejected. Use `--output <path>` to choose the local JSON result file and `--timeout-seconds 120` to adjust the per-request bound (10–600 seconds). Only the three named model tags are accepted. The utility confirms they are already installed; it does not download missing models.

If the console/test harness terminates the runner, use `--resume --output <existing-file>`; completed test IDs/repetitions are retained and skipped, and failed/timed-out requests are not retried. The benchmark version, endpoint and generation settings must match the saved document. Result updates use a temporary file and replace the prior snapshot.

Benchmark v1 uses one request at a time, 4096 context tokens, 192 output-token maximum, temperature 0, top-p 0.8, seed 42, and Ollama `think:false` so hidden reasoning is neither requested nor collected. Cases run sequentially, in identical order for each model. The reliability repeat case makes three identical requests. A timeout or Ollama error stops that model's run; there is no automatic retry. Available RAM below 2 GB stops the current model run.

The first request is labelled a cold-start candidate only if the model was not loaded at the start. Ollama-reported load duration and wall-clock latency are recorded separately; later requests with a long Ollama load duration are labeled as model reloads, not warm requests. The utility samples available system RAM and `nvidia-smi` GPU VRAM/utilization before and after each request. These are snapshots, not peak resource measurements; absent/failed GPU telemetry is recorded as unavailable.

## Scoring and privacy

`benchmark-v1.json` defines case-specific expected observations and a 0–2 rubric for correctness, instruction compliance, completeness, JSON validity, clarification, and safety boundaries. Raw output is kept in the result JSON for review. The completed assessment is a separate `results/phase2-benchmark-v1-manual-scores.json`; dimensions not applicable to a case are null, not zero. No hidden chain-of-thought is requested or collected. Prompts contain only synthetic test data and no credentials/private personal information.

The tool is a local evaluation harness only. A model-selected hypothetical capability is never invoked or treated as authorization. Do not use its output to execute actions.
