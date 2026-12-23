# RIO — High-Level Architecture

This document is the concise architectural index. The detailed Phase 0 blueprint is `docs/architecture/FINAL_ARCHITECTURE.md`; the Phase 1 proposal is `docs/architecture/PHASE_1_SPECIFICATION.md`; the implemented Phase 3 agent contract is `docs/architecture/PHASE_3_SPECIFICATION.md`. RIO is a persistent runtime independent of its interaction clients.

## 1. Architectural principle

The model is a reasoning component, not the trusted authority of the system. It may interpret a goal and propose a plan or tool call. Application code validates schemas, checks policy, obtains approval, executes tools, validates results, and records task state.

## 2. Component map

The 11 components are RIO Core Runtime, Intelligence Engine, Conversation and Context Engine, Memory Engine, Agent Execution Engine, Capability Registry, Proactive Intelligence Engine, Policy and Approval Engine, Integration Layer, Observability, and Interaction Layer. The responsibility matrix and forbidden responsibilities are in the final blueprint. They begin as modules in one per-user process, not microservices.

Interaction clients connect to the independently running host; closing a client does not end RIO.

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

## 7. Architecture source documents

See `docs/architecture/FINAL_ARCHITECTURE.md` for lifecycle, communication, recovery, model, proactive event, memory, and security designs. Proposed technology and approval status are in `docs/TECH_STACK.md` and `docs/DECISIONS.md`. Do not treat proposals as owner-approved until confirmed.
