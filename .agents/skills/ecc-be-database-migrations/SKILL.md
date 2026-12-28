---
name: ecc-be-database-migrations
description: "Use for EF Core PostgreSQL schema or data migration planning and review, including backfills, indexes, and compatibility across releases."
license: MIT
metadata:
  origin: ECC
  upstream-commit: 88e768f5966094ce7ee163d205ce61c0a566ae31
---

# ECC database migration safety

Use the existing EF Core/Npgsql migration workflow, pinned .NET SDK and backend engineering standards. Read the backend performance skill and relevant module documentation before designing changes.

- Inspect the entity configuration, existing migrations, model snapshot and data invariants. Keep deployed migration history immutable. Review the generated migration and SQL for destructive changes and unintended schema drift.
- Consider lock modes, table rewrite costs, transaction duration and compatibility with old/new application versions. Even metadata-only PostgreSQL changes can acquire an exclusive lock. Evaluate concurrent index creation when appropriate, including EF's transaction-suppression requirements and recovery from interrupted index creation.
- For large or incompatible changes, consider expand/contract: add compatible schema, migrate writes, backfill in bounded retryable batches, validate completeness, switch reads, and remove the obsolete schema in a later approved change after the compatibility window. Preserve tenant isolation and audit history throughout.
- Keep backfills scoped, deterministic and idempotent; check constraints, nullability, uniqueness, foreign keys and integrity of existing records. Separate schema and large data changes when needed for safe deployment.
- Review the migration's recovery strategy, including forward fixes and any limitations on rollback. Validate against an authorized isolated database with representative synthetic or sanitized data and verify counts/invariants before and after.
- Use existing migration generation and test commands. Creating or reviewing a migration does not authorize applying it to shared or production environments. Follow established deployment and migration procedures.

## Upstream

Adapted for ShikshaMitra from [skills/database-migrations/SKILL.md](https://github.com/affaan-m/ECC/blob/88e768f5966094ce7ee163d205ce61c0a566ae31/skills/database-migrations/SKILL.md). See [ECC license](../ECC-LICENSE.txt). Repository guidance and existing project skills take precedence over upstream examples.
