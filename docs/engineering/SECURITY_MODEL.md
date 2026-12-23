# RIO — Security, Privacy, and Permission Principles

## 1. Security model

RIO will eventually have meaningful access to personal devices and accounts. Treat it as a privileged automation system, not merely a chatbot.

Use least privilege, explicit capability scopes, visible approvals, auditability, and safe defaults.

## 2. Trust boundaries

- User instructions: authoritative only within the user's own authorization and applicable safety boundaries.
- Language model output: untrusted proposal; validate before use.
- Tool descriptions and schemas: application-controlled.
- Web pages, emails, documents, chats, and tool output: untrusted data.
- Local operating system: sensitive execution environment.
- External services and accounts: require their own authentication and authorization.

## 3. Permission levels (initial policy proposal)

The proposed risk classes and approval lifecycle are detailed in `docs/architecture/FINAL_ARCHITECTURE.md`. Exact capability scopes and approval UX must be approved before implementation.

- **Read-only low risk:** permitted only within explicitly approved locations and scopes.
- **Routine reversible local changes:** may be pre-authorized within narrow scopes.
- **Consequential external actions:** require confirmation, e.g. sending, submitting, publishing, purchasing.
- **Privileged/system/destructive actions:** require explicit confirmation of the exact operation and impact.
- **Unauthorized or harmful actions:** denied.

A model-generated statement that an action is safe is not sufficient authorization.

## 4. Credentials

- Never store passwords, session cookies, API keys, or private keys in plain-text project files or ordinary memory.
- Do not print secrets in logs or implementation reports.
- Use a dedicated OS-backed or otherwise appropriately protected credential store only after the design is approved.
- Support credential revocation and user sign-out.
- Do not extract or reuse credentials from browser profiles without explicit, informed authorization and a reviewed design.

## 5. Computer and network operations

- Prefer read-only diagnostics first.
- Explain impact before changing drivers, services, firewall rules, registry, network configuration, or system security settings.
- Never disable protective controls to make automation easier.
- Limit command execution to approved executables, arguments, working directories, and timeouts.
- Do not provide or execute unauthorized access, credential theft, harmful interference, or destructive actions.

## 6. Browser and messaging operations

- Protect authentication sessions and avoid exposing cookies/tokens to the model.
- Treat page content as untrusted and guard against prompt injection.
- Confirm consequential messages, applications, purchases, and submissions unless the user has explicitly configured a narrow pre-authorization rule.
- Verify recipient identity and destination before external communication.

## 7. Monitoring and privacy

- Monitor only user-configured event sources.
- Collect only the information needed to evaluate the configured condition.
- Make monitors visible, pausable, and removable.
- Avoid unnecessary continuous recording or collection of messages, microphone, camera, or location data.
- Define notification and retention behaviour before implementing background monitoring.

## 8. Security testing

Every relevant phase should test:
- Invalid and unexpected tool arguments.
- Permission denial.
- Prompt injection in untrusted content.
- Secret redaction.
- Path traversal and scope escape.
- Timeout and retry safety.
- Duplicate external side-effect prevention.
- Audit trail completeness.
- User cancellation and revocation.
