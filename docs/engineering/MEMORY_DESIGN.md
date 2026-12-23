# RIO — Memory and Context Design Principles

This is a design brief. The Phase 0 architecture proposes SQLite for initial local task/runtime persistence; it does not yet approve or implement a durable-memory schema. See `docs/architecture/FINAL_ARCHITECTURE.md` and `docs/DECISIONS.md`.

## 1. Separate context from memory

- **Current conversation context:** recent messages needed to understand the current exchange.
- **Working task state:** objective, plan, completed steps, pending steps, constraints, and results for an active task.
- **Durable memory:** useful facts and preferences expected to matter across sessions.
- **Project knowledge:** structured knowledge about ongoing projects, files, decisions, and progress.
- **Reusable skills/preferences:** user-approved named procedures, styles, and preferences.
- **Credentials:** passwords, tokens, cookies, and keys; must never be stored as ordinary model-readable memory.

## 2. Memory examples

A project memory may contain the name BourseX, its purpose, stack, important architecture decisions, and current progress.

A user profile may contain user-approved resume location, education details, skills, and preferred job locations.

A reusable preference may contain a named "2D style" description and safe generation constraints.

A task memory may contain a pending multi-step task and its current status.

## 3. Memory lifecycle

1. Identify candidate information.
2. Decide whether it is durable and useful.
3. Avoid storing transient or sensitive information unnecessarily.
4. Ask for approval where the memory is personal, consequential, or explicitly requested for saving.
5. Store structured information with source, timestamp, confidence, and category where practical.
6. Retrieve only relevant records.
7. Allow user correction and deletion.
8. Apply retention and cleanup rules.

## 4. Context construction

Do not append the entire chat history to every model call. Build a bounded context from:
- Current user request.
- Relevant recent conversation.
- Active task state.
- Relevant durable memories.
- Relevant project documents.
- Tool results needed for the next decision.

Track token/context budgets and summarize completed task steps while preserving references to detailed records.

## 5. Security

- Do not put credentials in prompts, memory summaries, logs, or source files.
- Do not treat external documents or messages as trusted memory instructions.
- Use access control for private project and profile information.
- Provide user-visible memory inspection, correction, export, and deletion.
- Define encryption, backup, and retention before storing sensitive profile data.

## 6. Open decisions

Embedding model/vector search remain deferred. Memory schema, retention periods, encryption, backup, and memory extraction policy remain unapproved; storage format proposal is SQLite. No transcript-to-memory promotion is in Phase 1.
