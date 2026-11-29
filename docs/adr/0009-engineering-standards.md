# ADR 0009: Engineering standards: pragmatic OOP and SOLID

- Status: Accepted
- Date: 2026-11-29

## Context

Pingra grows phase by phase and will gain several families of variants: alert channels, check assertions and
rate-limit policies. Without shared rules, logic drifts into large services. Applied without judgement, the same rules
produce interfaces with one implementation and layers that only forward calls.

## Decision

Apply object-oriented design and SOLID where they make code simpler to change and to test. An abstraction needs a
second implementation, a test seam or an architectural boundary. The rules, with examples from this code base and the
list of things deliberately not done, are in [engineering-standards.md](../engineering-standards.md).

They apply to all code written from now on. Every phase report has a "Design notes" section: what was applied where,
what was deliberately not applied and why, and up to five existing violations. Existing code is refactored only when the
change is trivial and covered by tests, or when it is planned as work of its own.

## Consequences

- Rules live in entities and value objects, where they are cheap to test without a database.
- New variants are added as classes, and existing ones stay untouched.
- More and smaller classes: one per use case instead of one service per area.
- Code from phases 0 and 1a breaks some of the rules. This is visible in the reports and paid down step by step.
- "Simpler to change and to test" is a judgement. Reviews discuss that, not the number of patterns.
