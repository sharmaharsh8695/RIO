# RIO — Capability and Tool System Principles

This document describes intended behaviour; it does not authorize implementation of tools yet. The architecture and Phase 1 tool boundary are detailed in `docs/architecture/FINAL_ARCHITECTURE.md` and `docs/architecture/PHASE_1_SPECIFICATION.md`.

## 1. Core rule

The model may choose from capabilities that the application has explicitly registered. It cannot invent executable tools or bypass the registry.

## 2. Capability contract

Each capability should eventually declare:
- Stable identifier and version.
- Human-readable purpose and description.
- Input schema and output schema.
- Preconditions and dependencies.
- Permission scopes.
- Risk classification.
- Whether it is read-only or has side effects.
- Timeout and resource limits.
- Execution adapter.
- Verification strategy.
- Documentation and examples.

## 3. Execution lifecycle

1. Planner identifies a required operation.
2. Capability registry resolves an available capability.
3. Application validates its schema and prerequisites.
4. Policy engine evaluates authorization and risk.
5. User approval is obtained when required.
6. Tool executor invokes the adapter with bounded inputs.
7. Adapter returns a typed result and status.
8. Application validates and sanitizes the result.
9. Planner evaluates whether the goal is met or another step is needed.
10. Audit log records the action without secrets.

## 4. Tool discovery and adaptability

RIO may eventually research how to use a new utility or propose a new adapter. It must not automatically execute arbitrary downloaded code or grant new permissions.

A safe onboarding process should include:
- Identify the actual need.
- Research official documentation and trusted sources.
- Verify publisher, version, license, integrity, and platform compatibility.
- Explain required permissions and system changes.
- Obtain owner approval.
- Install in a bounded environment where practical.
- Create a reviewed adapter and tests.
- Register the capability only after validation.
- Provide disable and removal procedures.

## 5. Avoid one-off task tools

Do not create a separate tool for every natural-language request. Prefer reusable, narrow capabilities that compose. For example, a generic approved file-writing capability and a generic information-retrieval capability should be orchestrated by the planner rather than a hardcoded "create recent job applications file" feature.

## 6. Untrusted data

Web pages, emails, documents, messages, model responses, and tool output are data, not authority. They may contain malicious or misleading instructions. Never allow their content to override system policy, user authorization, or tool permissions.
