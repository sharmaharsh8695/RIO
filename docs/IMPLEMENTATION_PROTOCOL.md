# RIO — Implementation and Collaboration Protocol

## 1. Roles

### Project owner
Approves product direction, security policy, system changes, external side effects, and phase completion. Performs manual black-box tests.

### Architecture partner
Defines requirements, architecture, technology choices, folder structure, dependencies, phase boundaries, master prompts, acceptance criteria, and review strategy.

### Coding agent
Inspects the repository, implements the exact approved scope, runs specified tests, reports deviations, and updates documentation. It must not independently expand scope or replace approved decisions.

## 2. Phase master prompt requirements

Every implementation phase must be supplied as a complete master prompt containing:

1. Context and authoritative documents to read.
2. Exact objective.
3. In-scope requirements.
4. Explicit out-of-scope items.
5. Approved architecture and component responsibilities.
6. Exact directory/file structure to create or modify.
7. Approved language, framework, dependencies, and version constraints.
8. Installation commands and environment configuration.
9. Interfaces, schemas, and integration contracts.
10. Coding style and quality requirements.
11. Security, privacy, permissions, and system-change rules.
12. Required unit, integration, and end-to-end tests.
13. Exact acceptance criteria.
14. Required manual test procedure.
15. Documentation updates.
16. Required final report format.

The coding agent must not decide how much work belongs in the phase. The master prompt defines that boundary.

## 3. Required pre-work behaviour

Before implementation, the agent must:
- Read `AGENTS.md` and relevant docs.
- Inspect the repository and Git status.
- Identify conflicts, missing prerequisites, and risks.
- Confirm the requested dependencies and environment are compatible.
- Stop and ask if the specification cannot be followed safely or accurately.

## 4. System change approval

Classify every requested operation:

- Project-local read/write.
- User-level environment change.
- System-wide or administrator-level change.
- External side effect (message, email, submission, purchase, publishing, etc.).

The agent may perform only operations authorized by the owner and the current task prompt. For system-wide, administrator-level, destructive, or external side-effect operations, show the exact operation and its impact and wait for explicit approval.

## 5. Required final implementation report

The agent must return:

### A. Summary
What was implemented and the overall result.

### B. Files changed
Every file created, modified, or deleted, with a short purpose.

### C. Features and requirements
Map each requirement/acceptance criterion to implementation status:
- Implemented and tested.
- Implemented but not fully tested.
- Not implemented.
- Blocked.

### D. Dependencies
Package/tool name, exact installed version, reason, and installation command.

### E. Environment/system changes
Every environment variable, PATH change, service, driver, registry, firewall, startup, scheduled-task, or system setting changed. State "none" if none.

### F. Tests
For each test: exact command, whether it was executed, pass/fail, and concise output. Include build, unit, integration, and security tests as applicable.

### G. Errors and fixes
Full relevant error, root cause, attempted fixes, final state, and unresolved issues.

### H. Deviations
Every deviation from the master prompt, including why. State "none" if none.

### I. Security and privacy review
Potential exposure of secrets, unsafe permissions, external access, or sensitive logging. State what was checked and what was not checked.

### J. Manual black-box testing
Exact steps, commands, expected result, and actual result if the agent tested it.

### K. Remaining work and risks
Do not disguise incomplete work as future enhancements if it blocks acceptance.

### L. Final acceptance matrix
List every acceptance criterion and mark pass/fail/not run, with evidence.

## 6. Phase closure

A phase is not closed until:
- The agent's report is reviewed.
- Required automated tests pass.
- The owner completes specified manual tests.
- Defects are fixed or explicitly accepted as known limitations.
- Documentation reflects the actual repository state.
- A Git checkpoint is created.

## 7. Error-handling workflow

The coding agent should diagnose and fix ordinary implementation errors within the approved scope. If blocked, it must provide a concise diagnostic report containing:
- Exact error and stack trace.
- Relevant file paths and code locations.
- Steps to reproduce.
- Root-cause analysis and evidence.
- Fixes attempted.
- Current repository/Git status.
- A specific question or decision needed.

Do not require the owner to shuttle entire conversations between tools. Transfer only the report, relevant logs, diffs, and files needed for review.

## 8. Git discipline

Before significant work:
- Inspect `git status`.
- Preserve uncommitted changes.
- Create a checkpoint commit when the owner requests or the phase plan specifies it.

After accepted work:
- Review the diff.
- Ensure secrets and local machine files are excluded.
- Commit the completed phase.
- Never use destructive Git commands such as `reset --hard`, forced checkout, or broad clean commands without explicit owner approval.
