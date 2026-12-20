# AI Working Journal

Running log of how AI (Claude Code, Opus 5.5) was directed: what I asked, what I accepted, what I challenged or overrode, and why. Unpolished by design.

---

## 2026-12-20 — Session 1: brief analysis, architecture, skeleton

### 1. Reading the brief
**Asked:** Read the brief and summarise what is being assessed.
**AI proposed:** Modular monolith, Postgres + Kafka in docker-compose, REST for commands/queries, Kafka + outbox for side effects, OpenAPI-generated Angular client. Broader claim lifecycle including `InfoRequested` and `Settled`.
**Accepted:** Monolith, REST-vs-Kafka split, outbox, OpenAPI contract.
**Overrode — scope:** Narrowed to the core flow only: claimant register/login → submit → track progress; staff log in via Azure AD → review → approve/reject; manager overview. Dropped the info-request loop and settlement.
*Why:* A 2–3h budget. The brief says a well-built narrow slice beats a rushed broad one, and every extra state multiplies transitions, tests and UI.

### 2. Backend choice
**Decided:** .NET (over Spring Boot).
*Why:* <!-- TODO: your reason (e.g. familiarity, team stack) -->

### 3. Staff identity
**Directed:** Staff do not register in our app; identity comes from Azure AD (Entra ID).
**AI design (accepted):** Keep a local `StaffMember` shadow row upserted just-in-time from token claims (`oid`, name, app roles), because claims need a stable FK for the assigned officer and the manager overview needs names without calling Graph. Roles come from Entra app roles, not our DB. A Development-only dev-token endpoint stands in for a real tenant locally.

### 4. Architecture doc before code
**Directed:** Design the entities and core domain before implementing anything.
**Result:** `docs/ARCHITECTURE.md` with 5 domain tables + outbox, a 4-state machine (`Submitted → UnderReview → Approved | Rejected`), exposure rules, and API surface. Domain implementation is held until the design is reviewed.
**Challenged in review:** <!-- TODO: anything you push back on after reading the doc -->

### 5. Skeleton
**AI did:** Scaffolded the solution (Domain / Infrastructure / Api + 2 test projects) using the .NET SDK Docker image, because no .NET SDK was installed locally. Added docker-compose (Postgres 17, Kafka 4.1 KRaft, API) and a health endpoint plus a smoke test. Verified `docker compose up` brings the stack up and `/health` returns 200.

Points the AI raised along the way:
- **.NET 10 (LTS), not 11.** The latest Npgsql EF provider (11.0) targets net11 only, so the restore failed. The AI pinned EF/ASP.NET packages to 10.x rather than move to .NET 11 (STS). LTS is the safer choice for an insurer platform.
- **Pinned exact package versions.** `dotnet add --version 10.*` floats; the AI replaced floats with exact versions for reproducible builds.
- **Vulnerability warning.** `Microsoft.Identity.Web` pulled a transitive `Microsoft.Bcl.Cryptography 10.0.2` with a high-severity advisory (GHSA-jhxf-6qff-p2jg). The AI added a direct reference to 10.0.16 to lift it. The build now has 0 warnings.
- **No Application/MediatR layer.** Endpoints call the aggregate and DbContext directly. At this size, a mediator is ceremony.

### 6. Challenged: the transactional outbox
**My first understanding:** One DB transaction wraps both the status change *and* the Kafka publish.
**AI clarified:** A Postgres transaction can only cover Postgres rows; Kafka is outside it (the dual-write problem). With the outbox, the transaction writes the claim update, the `ClaimStatusChange` row and an `OutboxMessage` row atomically. A background publisher later ships unpublished outbox rows to Kafka and marks them `PublishedAt`. If Kafka is down, events are delayed, not lost. Delivery is at-least-once, so the notification consumer dedupes on `SourceEventId`.

**My alternative:** Use the TypeORM-style transaction callback, which EF Core supports via `CreateExecutionStrategy().ExecuteAsync(...)` + `BeginTransactionAsync`. Commit the DB changes, then publish to Kafka, and roll back if anything fails.
**AI's counter-argument:**
- Commit-then-publish: once committed there is nothing to roll back, so a failed publish leaves an Approved claim with no event.
- Publish-then-commit (inside the callback):
  - If the commit fails after a successful publish (concurrency conflict, connection drop), the event is already in Kafka and can't be recalled.
  - The same happens when a publish times out but was actually accepted.
  - A process crash between publish and commit never reaches the rollback code at all.
  - It also holds DB locks open across a network call to Kafka.
- The callback can only undo DB writes, and only when an exception is thrown.

**Takeaway:** The callback idea is sound, but only if everything inside it lives in one database. The outbox does that by turning "publish an event" into "insert a row".
**Decision:** <!-- TODO: your call — e.g. "kept the outbox" -->
