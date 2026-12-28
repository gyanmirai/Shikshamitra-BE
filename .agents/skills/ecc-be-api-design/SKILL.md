---
name: ecc-be-api-design
description: "Use when designing or reviewing ABP HTTP API contracts, DTOs, pagination, filtering, status handling, or frontend/backend compatibility."
license: MIT
metadata:
  origin: ECC
  upstream-commit: 88e768f5966094ce7ee163d205ce61c0a566ae31
---

# ECC API design

Follow AGENTS.md, docs/best-practices.md, the affected module API documentation and the required security and performance guidance. Preserve established ABP conventions and application-service contracts.

- Start by tracing the existing controller, application service, DTOs, domain invariant and frontend caller. Confirm the ownership of the contract before designing a new endpoint.
- Use HTTP semantics appropriate to the existing endpoint style. Preserve ABP response and error handling, permission identifiers, route names, DTO fields and serialization unless a contract change is part of the task.
- Make pagination bounded and ordering deterministic. Use available ABP request/response shapes and existing filters; review indexes and query projections with the backend performance skill.
- Validate server-side inputs, sort and filter options. Derive tenant identity and UserScope from the authorized server context. Check resource ownership and authorization independently of client-supplied IDs.
- Preserve idempotency and transactional consistency for retryable or financial operations; follow the Finance Engineering Constitution where applicable.
- Evaluate compatibility with current consumers and existing records. Document changed contracts in the owning module docs and update the affected RTK Query clients where required.
- Select focused application and HTTP API tests for response shape, validation, permission, tenant isolation, filtering and relevant error cases. Use the project's target of p95 below 1,000 ms for changed interactive APIs.

## Upstream

Adapted for ShikshaMitra from [skills/api-design/SKILL.md](https://github.com/affaan-m/ECC/blob/88e768f5966094ce7ee163d205ce61c0a566ae31/skills/api-design/SKILL.md). See [ECC license](../ECC-LICENSE.txt). Repository guidance and existing project skills take precedence over upstream examples.
