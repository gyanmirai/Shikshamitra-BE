---
name: ecc-be-review-verification
description: "Use for code-review findings and focused validation of substantial ABP backend changes, especially before handoff or PR review."
license: MIT
metadata:
  origin: ECC
  upstream-commit: 88e768f5966094ce7ee163d205ce61c0a566ae31
---

# ECC backend review and verification

Use this as a checklist within Superpowers review and verification. Follow AGENTS.md, docs/best-practices.md, relevant module docs, permissions and performance standards.

## Review

- Inspect the scoped diff and trace controllers, contracts, application services, domain invariants, repositories and persistence. Read relevant callers, validators and tests before reporting findings.
- Check authorization, tenant boundaries, UserScope, data integrity, transaction consistency, API compatibility and query performance. Use the backend security, API design, or migration skill when that surface is affected.
- Report actionable findings with file and line, a concrete input/state and consequence, and why existing guards or tests fail to cover it. Calibrate severity to impact, consolidate duplicates and distinguish confirmed regressions from open questions. A review with no findings is valid.

## Verification

- Use the pinned .NET SDK and existing focused build and test commands. Choose the affected domain, application, EF or HTTP API suites and required docs and security checks from AGENTS.md. Include applicable startup, HR and release checks when required.
- Inspect command exit status, failures, skips and evidence. Distinguish baseline issues when supported by evidence. Use project coverage and performance targets where applicable.
- Run `git diff --check`, inspect the final scoped changes, preserve unrelated edits and use task cleanup for generated output. Follow the existing migration, GitHub Actions and publishing policies.

## Upstream

Adapted for ShikshaMitra from [agents/code-reviewer.md](https://github.com/affaan-m/ECC/blob/88e768f5966094ce7ee163d205ce61c0a566ae31/agents/code-reviewer.md) and [skills/verification-loop/SKILL.md](https://github.com/affaan-m/ECC/blob/88e768f5966094ce7ee163d205ce61c0a566ae31/skills/verification-loop/SKILL.md). See [ECC license](../ECC-LICENSE.txt). Repository guidance and existing project skills take precedence over upstream examples.
