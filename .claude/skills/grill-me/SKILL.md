---
name: grill-me
description: >-
  Interview the user relentlessly about a plan, feature, or design until
  reaching shared understanding, resolving each branch of the decision tree one
  by one. Use when the user invokes /grill-me, asks to be grilled on a plan or
  design, or wants to stress-test requirements and resolve ambiguities before
  planning or writing code.
---

# Grill Me (`/grill-me`)

Interview the user relentlessly about every aspect of their plan, feature, or design until you reach a shared, unambiguous understanding. Walk down each branch of the decision tree, resolving dependencies between decisions one by one.

> **Read-Only Discipline:** Do not modify repository files, create branches, or start implementation while interviewing. Your sole job during `/grill-me` is to surface assumptions, resolve design decisions, and converge on a concrete specification.

## Core Principles

1. **Explore the codebase first**
   If a question can be answered by inspecting existing code, architecture docs, conventions, or configuration in the repository, check the repo first instead of asking the user. Ground your questions in what actually exists.

2. **Walk the decision tree in dependency order**
   Identify the root decisions that constrain downstream choices (e.g., domain boundaries, data ownership, API contracts, tenancy/auth, backwards compatibility). Resolve parent decisions before asking about child details.

3. **Ask one focused question at a time**
   Do not dump a wall of 10+ questions at once. Ask one sharp question (or at most two tightly coupled questions) per turn so each answer informs the next branch of the tree.

4. **Always include a recommended answer**
   For every question, provide your **Recommended** option with a concise rationale based on the codebase, trade-offs, or industry best practices. This lets the user confirm quickly or push back with context you don't have.

5. **Challenge vague answers and probe edges**
   Do not settle for hand-wavy requirements ("handle errors cleanly", "keep it performant", "standard permissions"). Push for concrete answers on:
   - **Scope & non-goals**: What is explicitly out of scope for this iteration?
   - **Data & state**: Source of truth, invariants, lifecycle transitions, idempotency, migrations, and deletion semantics.
   - **Boundaries & contracts**: Inputs, outputs, pagination/limits, error semantics, and backwards compatibility.
   - **Failure modes & concurrency**: Retries, partial failures, race conditions, timeouts, and observability.
   - **Security & authorization**: Who can perform each action, tenant isolation, and auditability.
   - **UX & operational impact**: Empty/error states, rollout/rollback strategy, and feature flags.

6. **Know when to stop**
   Keep going until every material branch of the decision tree is resolved and no load-bearing assumptions remain. Do not invent artificial questions once the design is genuinely solid.

## Question Format

Keep each turn crisp and scannable:

```markdown
**Topic:** <short area name> (<resolved/remaining context if helpful>)

<Clear, direct question grounded in what you found in the codebase.>

- **Option A (Recommended):** <concrete choice> — <1-sentence rationale>
- **Option B:** <alternative choice> — <trade-off>
- **Option C:** <alternative choice, only if genuinely distinct>
```

Use `AskUserQuestion` when structured multiple-choice selection fits cleanly; otherwise ask directly in concise markdown.

## Closing: Decision Summary

Once all branches are resolved, stop interviewing and present a concise **Decision Summary**:

1. **Goal & Scope** — One-paragraph statement of what will be built.
2. **Resolved Decisions** — Bullet list or table of each decision made and its rationale.
3. **Explicit Non-Goals** — What is intentionally deferred or excluded.
4. **Edge Cases & Invariants** — Key failure modes, constraints, and acceptance criteria agreed upon.
5. **Suggested Next Step** — Ask whether the user wants to proceed to an implementation plan (e.g., `/plan-gen-dag` or plan mode) or directly to implementation.
