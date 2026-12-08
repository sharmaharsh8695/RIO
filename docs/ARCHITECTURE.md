# RIO — High-Level Architecture (Technology-Neutral Baseline)

This document defines architectural responsibilities, not a final framework or package selection. Concrete technology choices must be recorded in `TECH_STACK.md` and `DECISIONS.md` after verification.

## 1. Architectural principle

The model is a reasoning component, not the trusted authority of the system. It may interpret a goal and propose a plan or tool call. Application code validates schemas, checks policy, obtains approval, executes tools, validates results, and records task state.

## 2. Conceptual components

### A. Interaction layer
Receives user input and presents responses. Future adapters may include desktop, mobile, voice, and remote clients. It should not contain core reasoning or operating-system side effects.

### B. Conversation and task context manager
Maintains the current conversation context, active task state, relevant history, and references to durable memories. It should construct bounded model context rather than append all historical content.

### C. Reasoning/model adapter
Provides a provider-independent interface for calling selected language or multimodal models. It handles model request/response normalization, timeouts, context limits, structured outputs, and provider errors. Provider-specific details stay behind adapters.

### D. Planner and task orchestrator
Converts a goal into a plan with steps, dependencies, expected outputs, risk classification, and completion conditions. Tracks execution state and decides when to continue, clarify, retry within limits, or stop.

### E. Memory service
Manages working context, durable user-approved memories, project knowledge, and reusable preferences. Memory retrieval must be relevance-based and access-controlled.

### F. Capability registry
Stores descriptions and schemas for available capabilities, their prerequisites, permissions, risk levels, and adapter references. The registry is the source of available tools; the model must not invent executable tool names.

### G. Policy and approval engine
Evaluates whether a proposed action is allowed, requires confirmation, is denied, or needs additional authorization. This logic must be deterministic application code, not a prompt-only convention.

### H. Tool execution service
Validates arguments, checks authorization, invokes the correct adapter, applies timeouts and execution limits, captures sanitized results, and reports status.

### I. Tool adapters
Narrow interfaces to external systems: local files, approved Windows operations, browser automation, research providers, media utilities, and later Android integration. Adapters must not bypass the policy engine.

### J. Event and monitoring service
Runs explicitly configured monitors, receives permitted events, evaluates conditions, and triggers approved workflows. It must support pause/disable, status visibility, and audit history.

### K. Observability and audit
Records task transitions, tool calls, approvals, failures, and verification outcomes while excluding secrets and unnecessary personal content.

## 3. Standard task lifecycle

1. Receive user request.
2. Identify intent, desired outcome, constraints, and relevant context.
3. Retrieve only relevant memories.
4. Determine whether clarification is necessary.
5. Build a plan and identify required capabilities.
6. Validate that each capability exists and its prerequisites are met.
7. Classify risk and obtain required approval.
8. Execute one bounded step at a time.
9. Validate each result against its expected output.
10. Update task state and relevant memory only when appropriate.
11. Continue, ask, recover within limits, or stop.
12. Report completed, incomplete, and unverified work accurately.

## 4. Separation of concerns

- Model providers must be replaceable without rewriting tool adapters.
- Tool adapters must be replaceable without rewriting the planner.
- User interfaces must be replaceable without rewriting the reasoning engine.
- Permission policy must not depend on the model obeying a natural-language instruction.
- Memory storage must not be mixed with authentication secrets.
- Background monitoring must not be implemented as an unbounded conversation loop.

## 5. Failure handling

Every operation should have explicit outcomes such as success, failure, timeout, denied, needs approval, invalid input, unavailable capability, and partial completion. Retry only when the operation is safe to retry and the retry policy allows it. Never retry external side effects blindly.

## 6. Deployment direction

Initial development is expected to target the owner's Windows 11 computer. The architecture should leave room for a later Android companion and secure remote access, but neither should be implemented prematurely. A remote-access design must address authentication, transport security, device trust, exposure to the public internet, and revocation.

## 7. Not yet decided

The following require investigation and approval:
- Main implementation language/runtime.
- Desktop interaction approach.
- Local model and model-provider interface.
- Persistent storage and memory database.
- Vector search/RAG, if justified.
- Voice stack.
- Browser automation stack.
- Windows automation interface.
- Android companion approach.
- Event monitoring and background service approach.
- Packaging and startup behaviour.

Do not infer these decisions from this conceptual architecture.
