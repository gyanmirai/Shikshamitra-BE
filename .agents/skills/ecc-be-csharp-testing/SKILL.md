---
name: ecc-be-csharp-testing
description: "Use when writing or reviewing xUnit tests for ABP domain rules, EF Core persistence, application services, and HTTP API contracts."
license: MIT
metadata:
  origin: ECC
  upstream-commit: 88e768f5966094ce7ee163d205ce61c0a566ae31
---

# ECC C# testing

Follow the repository test layout, .NET SDK in global.json, ABP test infrastructure and API testing guide. Use the installed xUnit, Shouldly, NSubstitute and WebApplicationFactory utilities as appropriate.

- Select the layer that owns the behavior. Use domain tests for invariants, application tests for orchestration and permissions, persistence tests for query and mapping behavior, and HTTP API tests for authentication and serialized contracts.
- Structure tests with Arrange, Act and Assert, clear scenario names and expected outcomes. Use xUnit theories for related boundary cases and existing fixtures/builders for deterministic synthetic data.
- Mock external dependencies where needed; reuse ABP dependency injection and unit-of-work test helpers. Exercise actual EF/PostgreSQL semantics using the existing authorized integration harness when an in-memory provider cannot prove them.
- Verify observable state, persisted outcomes and relevant failure behavior. Cover tenant, UserScope, permissions, authorization and transactional consistency when affected.
- Avoid brittle assertions on private implementation details, timing-dependent sleeps and shared mutable fixture state. Use isolated data and reset state between tests.
- Run focused `dotnet test` commands in the appropriate test project, using existing module/tier filters and task cleanup paths. Follow mandatory release checks from AGENTS.md when applicable. Apply local coverage and test tooling conventions without adding libraries.

## Upstream

Adapted for ShikshaMitra from [skills/csharp-testing/SKILL.md](https://github.com/affaan-m/ECC/blob/88e768f5966094ce7ee163d205ce61c0a566ae31/skills/csharp-testing/SKILL.md). See [ECC license](../ECC-LICENSE.txt). Repository guidance and existing project skills take precedence over upstream examples.
