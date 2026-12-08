# RIO — AI Engineering Learning Map

The owner has backend development experience but is new to AI/ML and agentic systems. Teach concepts in the order needed to make informed engineering decisions. Avoid assuming ML research expertise.

## 1. Language model foundations
- What an LLM is and is not.
- Tokens, tokenization, context windows, input/output limits.
- Model weights, inference, quantization, latency, throughput.
- System/user/tool messages and conversation formatting.
- Hallucination, uncertainty, and model evaluation.

## 2. Model interaction
- Prompt structure and instruction hierarchy.
- Structured output and JSON/schema constraints.
- Tool/function calling: model proposes a call; application validates and executes it.
- Streaming, timeouts, retries, and provider errors.
- Local model serving versus hosted inference.

## 3. Agentic systems
- Agent versus ordinary request/response chatbot.
- Planner, executor, state machine, and bounded agent loop.
- Task decomposition and dependency graphs.
- Observation, result validation, reflection, and recovery.
- Stop conditions, iteration budgets, and loop prevention.
- Human approval and deterministic policy enforcement.

## 4. Memory and retrieval
- Conversation context versus durable memory.
- Working memory, episodic/task history, semantic facts, and user preferences.
- Memory extraction, relevance scoring, retrieval, correction, deletion, and retention.
- Embeddings and vector search.
- RAG: retrieval, grounding, citations, and evaluation.
- Credential vaults are not ordinary AI memory.

## 5. Multimodal systems
- Speech recognition and text-to-speech.
- Image understanding and vision-language models.
- Image generation and diffusion concepts at a practical level.
- Audio/video processing and local hardware limitations.

## 6. Tool engineering
- Capability descriptions and input/output schemas.
- Adapter pattern and provider abstraction.
- Sandboxing, least privilege, allowlists, and audit trails.
- Tool output validation and untrusted content.
- Installation and onboarding of new capabilities under approval.

## 7. Evaluation and reliability
- Unit tests for deterministic code.
- Scenario-based agent evaluations.
- Tool-selection accuracy and argument correctness.
- Task completion rate and safe-abstention rate.
- Regression datasets, reproducibility, and observability.

## Teaching rule

For each concept:
1. Explain it in simple language.
2. Relate it to familiar backend concepts where useful.
3. Show a concrete example.
4. Explain failure modes and trade-offs.
5. Explain how it affects RIO's architecture.
6. Only then use it to make an implementation decision.

Do not teach unrelated mathematical or ML theory unless a concrete RIO decision requires it.
