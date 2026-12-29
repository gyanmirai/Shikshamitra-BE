---
name: ecc-be-security-review
description: "Use for defensive review of ABP authentication, server authorization, tenant/UserScope filtering, sensitive data and confidential configuration."
license: MIT
metadata:
  origin: ECC
  upstream-commit: 88e768f5966094ce7ee163d205ce61c0a566ae31
---

# ECC backend security review

Read the canonical permission-consistency standard, AGENTS.md and applicable module documentation. For finance work, follow the Finance Engineering Constitution. This checklist supplements the repository's Security Regression workflow.

- Trace permission definitions, authorization at the server entry point, resource ownership and UserScope filtering through the query or mutation. Keep ABP tenant filters enabled and ensure explicit tenant predicates match the server tenant.
- Verify that missing identity, missing scope, revoked grants or failures cannot widen access. Review relevant list, detail, mutation, export, report and background-worker paths.
- Validate untrusted inputs on the server. Review query construction for parameterization; check file type/size and storage path boundaries where applicable.
- Verify transactional and idempotent behavior for sensitive writes. Protect audit history and confidential student, staff and financial information in DTOs, errors, logs and exports.
- Check changed config and dependency references for secret exposure or known risks using existing local tools. Report file/line and category without reproducing credentials or personal data.
- Use existing focused authorization, tenant and scope tests with isolated test data and identities. Verify expected allowed and denied behavior, including absence of unauthorized side effects. Follow required local security regression checks for the affected surface.

## Upstream

Adapted for ShikshaMitra from [skills/security-review/SKILL.md](https://github.com/affaan-m/ECC/blob/88e768f5966094ce7ee163d205ce61c0a566ae31/skills/security-review/SKILL.md). See [ECC license](../ECC-LICENSE.txt). Repository guidance and existing project skills take precedence over upstream examples.
