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
*Why:*
- .NET is a mature Microsoft framework with first-party or well-established libraries for everything this brief needs:
  - EF Core + Npgsql for Postgres
  - Microsoft.Identity.Web for Azure AD / Entra ID
  - Confluent.Kafka
  - built-in `BackgroundService` for workers
  - built-in OpenAPI generation
- Familiarity with the language.

### 3. Staff identity
**Directed:** Staff do not register in our app; identity comes from Azure AD (Entra ID).
**AI design (accepted):** Keep a local `StaffMember` shadow row upserted just-in-time from token claims (`oid`, name, app roles), because claims need a stable FK for the assigned officer and the manager overview needs names without calling Graph. Roles come from Entra app roles, not our DB. A Development-only dev-token endpoint stands in for a real tenant locally.

### 4. Architecture doc before code
**Directed:** Design the entities and core domain before implementing anything.
**Result:** `docs/ARCHITECTURE.md` with 5 domain tables + outbox, a 4-state machine (`Submitted → UnderReview → Approved | Rejected`), exposure rules, and API surface. Domain implementation is held until the design is reviewed.
**Challenged in review:** See entries 6–13: the outbox and its alternatives, table naming, worker hosting, auto-assignment, and no-officer handling.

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
**Decision:** Kept the transactional outbox, after testing three alternatives (entries 7–9). Every option that publishes to Kafka in the request has a window where the two systems can end up out of sync.

### 7. Challenged: Kafka transactions instead of the outbox
**Asked:** Doesn't Kafka have commit/rollback?
**AI answer:** Yes (`TransactionalId`, `BeginTransaction` / `CommitTransaction` / `AbortTransaction`), but Kafka transactions only cover Kafka: atomic writes across topics/partitions and consume-process-produce. They can't include a Postgres commit, and Kafka doesn't support XA/2PC. Kept: the outbox. Adopted from this: **idempotent producer** for the outbox publisher.

### 8. Challenged: both commits in one try/catch
**My proposals, in sequence:**
- Wrap the Postgres commit and the Kafka commit in one try/catch and abort both on error.
- Reverse the order of the two commits.
- Add an explicit DB rollback in the catch.

**AI review of my code:**
- Real bugs:
  - `CommitTransaction()` was never called, so every event would be lost.
  - The message was produced on a different producer from the one with the transaction.
  - A fixed `TransactionalId` shared across concurrent requests fences them against each other.
  - EF's retry strategy would re-run the Kafka steps.
- With the bugs fixed, the gap remains:
  - Whichever system commits first can't be undone if the second fails. Postgres: `RollbackAsync` after a commit throws. Kafka: the log is append-only and consumers may already have read the message.
  - Reversing the order only swaps "lost event" for "phantom event".
  - Crashes skip the catch.
  - A commit that times out may actually have succeeded.

**What I took away:** Commit is the point of no return in both systems; rollback only undoes uncommitted work. The fix is one commit, not a cleverer ordering of two.

### 9. Challenged: do the approval in a Kafka consumer
**My proposal:** If the dual write is the problem, publish the approval to Kafka and let a consumer update the DB.
**AI analysis:** This removes the dual write from the API, but:
- the officer gets a 202 instead of a result
- approvals stop when Kafka is down
- the consumer needs an outbox anyway to publish the `ClaimApproved` fact (a command can still be rejected, so notifications must key off the fact)

**Decision:** Approvals stay synchronous REST. Async command processing fits automated steps nobody waits on. That led to using it for **auto-assignment**.

### 10. Naming the outbox table
**My suggestion:** Call it `events`.
**AI pushback:** "Outbox" is the recognised pattern name. `events` suggests event sourcing (an events table as source of truth) and collides with `ClaimStatusChange` and the `claims.events` topic. Middle ground: `outbox_events`.
**Decision:** Keep the standard name: entity `OutboxMessage`, table `outbox_messages`.

### 11. Where the background workers run
**AI proposed:** `BackgroundService`s inside the API process (one deployable, simple local run).
**Overrode, partially:** A worker crash or leak can take down the API, which must stay up. Agreed to keep it in-process **for the assessment only**, recorded as a known risk with a planned split into a `Claims.Worker` host.

### 12. Resolving the open questions
- **Markets:** six countries; placeholder codes.
- **Managers:** can approve or reject any claim (AI recommended this; otherwise claims get stuck when an officer is away).
- **Assignment:** I decided on **automatic** assignment, not officer self-pick-up.
  - AI proposed least-loaded, triggered by a Kafka consumer on `ClaimSubmitted`. Accepted.
  - Market ignored for now, since the brief doesn't require it.
  - The pick-up endpoint was removed and status history gained a `System` actor.

### 13. Challenged: what if no officer exists at assignment time?
**My first idea:** Don't commit the offset, so the message stays in Kafka and is retried.
**AI pushback:**
- Offsets are one position per partition, not per-message acks, so committing a later offset implicitly commits the skipped one.
- Not committing doesn't cause redelivery while the consumer runs; only a restart or rebalance re-reads it.
- Kafka isn't a per-message-ack queue like SQS/RabbitMQ (Kafka 4 share groups are the exception, but still preview).

**My second idea:** Check for officers *before* consuming, and don't consume until one exists.
**AI correction of its own earlier claim:** The AI had said a stuck assigner would block claimant notifications. That was **wrong**: `ClaimAssigner` and `NotificationProjector` are separate consumer groups with independent offsets.
**Result: my approach adopted:** `consumer.Pause()` / `Resume()`. Use `Pause` rather than not polling, to avoid eviction after `max.poll.interval.ms`.
- Limitation identified: it breaks only with market-aware routing (an HK claim with no HK officer would block SG claims on the same partition).
- Future plan for that case: market-filtered query at assignment + a periodic sweep for unassigned claims. I pushed back on the AI's `OfficerOnboarded` event; a sweep alone is enough.

### 14. Understanding producer acks
- I clarified the direction: the **broker** acks to the **producer**.
- `await ProduceAsync(...)` sends and waits for that ack; our code writes no ack logic.
- `Acks = All` is a durability setting (how many replicas must store the message), not a delivery guarantee.
- At-least-once comes from acks + retries + marking `PublishedAt` only after the ack. Dedupe on the consumer side makes the effect exactly-once.

### 15. Entities review: overrode Azure AD as the source of roles
**AI proposed:** Staff roles (`Officer` / `Manager`) come from Azure AD app roles in the token.
**Overrode:** Many organisations don't have a clean role-to-access mapping in their AD. Roles should live in our app, where the mapping is explicit.
**AI follow-up (accepted):** With roles in our DB, JIT-created staff must get **no roles by default**. Otherwise anyone in the tenant could sign in and approve claims. A manager grants roles; the first manager is seeded from config.

### 16. Designed RBAC: users, roles, permissions, enforcement
**I set the structure:** users table, roles table, role → access mapping, and how access is validated.
**Decisions:**
- **One `users` table + 1:1 profile tables per user type.** I asked what happens when claimants and staff need different details; profile tables answer that without nullable sprawl. No profile tables are built for now (see below). The AI reversed its earlier "separate Claimant/StaffMember tables" suggestion: with RBAC, roles need one table to attach to.
- **`IdentityProvider` (`Local` / `AzureAd`)** says how a user logs in. We don't store the token issuer; it's config.
  - Tokens are routed to the right validator by `iss`, then fully validated.
  - Azure AD users are matched by `oid`, never by email (account-takeover risk). Email is unique per provider.
- **Flat roles** (`Claimant`, `Officer`, `Manager`): no hierarchy table; Manager gets Officer's permissions explicitly.
- **Permissions are actions, not pages.** `/api/me` returns permissions; Angular maps its own routes to permissions. 401 → login, 403 → access denied, no role → access pending.
- **Role → permission mapping seeded via migration** (reviewed in code); an admin UI is out of scope.
- **Staff profile details:** AI proposed a `staff_profiles` table (employee id, department) filled in by the manager when granting a role. **I cut it, and `claimant_profiles` (date of birth, address) too:** the claim flow is the priority, and `users` already holds name, email and phone. Both profile tables are in future enhancements; the 1:1 profile pattern stays as the plan for when they're needed.

### 17. Permission caching: explored, then deferred
**AI first proposed:** In-memory cache, 60s TTL.
**I challenged:**
- Why only 60s?
  - AI: the TTL bounds how long a revoked permission keeps working, because an in-memory cache is only invalidated on one instance.
- Why not no expiry?
  - AI: multi-instance staleness, crash between commit and evict, out-of-band DB changes and unbounded memory would all become permanent.
- Use Redis cache-aside instead?
  - AI: right pattern; it fixes multi-instance invalidation. But a reader can write stale permissions back after the manager's delete (cache-aside race).
- Lock the row FOR UPDATE and update Redis in the same transaction?
  - AI: Postgres readers don't wait on row locks (MVCC), and Redis isn't in the Postgres transaction (the dual write again).
  - Locking works only if readers also take `FOR SHARE` and hold it through their Redis write: correct, but DB locks across a Redis call.
- Use Redis locks?
  - AI explained the mechanics:
    - acquire with `SET NX PX`
    - release with a token-checked Lua delete
    - waiters retry with backoff until a timeout, then fall back to the DB
  - Limitation: the lock can expire while a stalled holder is still working.
  - The simplest correct option: readers `SET NX`, the manager overwrites after commit.

**AI also corrected itself:** caching was premature. The permission lookup is a ~1ms indexed join.
**Decision:** No cache for now; permissions are read from the DB per request (immediate revocation). The Redis design and its three race fixes are documented as the scaling plan (ARCHITECTURE §10).

### 18. Entities first, then a column-by-column review of `claims`
**Directed:** Build the entity classes (shape only) before any behaviour, and review them.
**AI did:** Entity classes with private setters (changes only via future methods), read-only collections, users referenced by id, enums starting at 1. `OutboxMessage` placed in Infrastructure. Builds clean.

**I challenged:** Why so many columns on `claims`?
- **AI proposed cutting** `AssignedAt`, `DecidedById`, `DecidedAt` and `DecisionReason`, because they duplicate the status-change timeline.
- **Overrode: kept them.** The timeline accumulates history per claim; reading the current decision from `claims` is simpler and cheaper.
  - AI agreed: they can't drift, since the same `Claim` method writes both in one transaction with private setters.
  - Documented as deliberate denormalisation (`claims` = current state, `claim_status_changes` = history).
- **PolicyNumber: dropped.**
  - Asked where it comes from: the customer's policy, held in Chubb's policy administration system, which we don't have.
  - Unverified free text adds little. Policy validation stays out of scope.
- **ClaimNumber: kept, auto-generated.**
  - **One global custom Postgres sequence** (`claim_number_seq`), not one per market.
  - Unique, never blocks, gaps acceptable.
  - A per-market yearly counter table would lock per submission; only needed if gap-free numbering were a regulatory requirement.
  - The domain formats `SG-MTR-2026-000123`; unique index as a safety net.
- **Currency: kept** even though it's derivable from Market (simple reads; preserves the currency at submission).
- **ApprovedAmount: partial approvals allowed** (0 < amount ≤ claimed).
- **SubmittedAt:** clarified it's mainly the sort key for staff work lists (oldest first), plus claim age and time to decision.

### 19. Notifications for all users
**I asked:** Why only claimants? Make notifications work for every user.
**Changes:**
- `ClaimantId` → `UserId`.
- Officers are now notified on `ClaimAssigned` ("new claim assigned to you").
- `notifications.view-own` granted to all roles.
- Since one event can now notify several people, uniqueness is `(SourceEventId, UserId)` instead of `SourceEventId` alone.

**Clarified:**
- `SourceEventId` is the outbox row's id carried in the Kafka message. It's not a FK (outbox rows are cleaned up) and isn't Kafka's offset (a re-publish gets a new offset).
- Mark-as-read is a POST (it changes data), not a GET.
- Email/SMS stay out of scope (would be another consumer).

**Feedback to the AI:** The explanations were overcomplicating simple things; keep answers short.

### 20. EF Core mapping + first migration
**Asked:** What EF Core mapping is (with an example), and why not just use migrations?
**Clarified:** The migration is generated *from* the mapping. Hand-written SQL migrations (DbUp/Flyway) would still need the mapping for EF to query, so we use EF migrations.
**AI did:**
- One configuration class per table, with snake_case naming (`EFCore.NamingConventions`).
- A check constraint ties credentials to the provider.
- `claim_number_seq`, and `xmin` for concurrency.
- Indexes chosen for the actual queries: work lists, least-loaded count, my notifications, and a partial index on unpublished outbox rows.
- Roles, permissions and the role → permission map seeded via `HasData`.
- `InitialCreate` applied to the Postgres container and verified with psql.

### 21. Claim domain logic
**AI built:**
- `Claim.Submit` / `AssignTo` / `Approve` / `Reject`. Each checks its rules, updates fields, appends a timeline entry and raises a domain event.
- Three exception types, mapped by the API later: validation → 400, forbidden → 403, invalid transition → 409.
- `Decider` carries the caller's permission flags, so the domain never sees role names.

23 unit tests cover:
- claim number and currency per market
- invalid amounts, future dates and missing reasons
- the assigned-officer vs manager rule
- partial approval
- terminal states
- the full timeline

**Bug caught while designing:**
- "Incident date not in the future" checked against UTC would reject valid claims: 07:30 in Singapore is still yesterday in UTC.
- Fix: the rule uses the market's local date. A test pins it.

**Changed from the doc:** `ClaimAssigned` carries `OfficerId`, not the officer's name (the domain doesn't know names). Every event carries ClaimNumber and ClaimantId, so consumers don't need lookups.

### 22. Rules moved out of the entity: controller → service → repository
**Asked:** Why is the logic inside `Claim`, an entity? Where would the endpoint get the claim number sequence and clock from? Doesn't this mean endpoints run SQL? Where did Chubb ask for controller–service–repository?

**AI admitted:** The brief doesn't ask for any pattern; I had guessed.

**Decided (user):**
- Use controller → service → repository. It's cleaner and controllers never touch the database.
- Keep Domain and Infrastructure as separate projects.
- After the AI's critique of putting services in Api, put them in a new `Claims.Application` project instead (option A), so the Kafka workers can call the same services.

**AI did:**
- Entities are now plain data (public setters), in `Entities/`, `Enums/`, `Events/`, `Exceptions/`.
- `ClaimService` holds all claim rules. Repositories, `IOutbox` and `IUnitOfWork` are interfaces in Application, implemented in Infrastructure.
- `AssignAsync` returns `AlreadyAssigned` for redelivered events and `NoOfficerAvailable` instead of throwing, so the worker can pause.
- Added `NotFoundException` (404) and `ConcurrencyConflictException` (409).
- The 23 entity tests were ported to `ClaimService` with in-memory fakes (25 now).
- Added 2 Postgres integration tests (throwaway DB): the full lifecycle writes claim, timeline and outbox rows together, and a stale write is rejected by `xmin`.
- No migration needed: the schema didn't change.

**Trade-off accepted:** With public setters, nothing stops other code from editing a claim directly. "Only `ClaimService` changes claims" is a convention, not compiler-enforced.

**Pitfall avoided:** New timeline rows added to an already-loaded claim have client-generated ids. Without `ValueGeneratedNever()`, EF can treat them as existing rows and issue an UPDATE instead of an INSERT. Configured it, and the integration test confirms the insert.

### 23. Stopping at the time cap
**Decided (user):** Submit now. Time spent had passed the brief's 5-hour hard cap.

**AI's view:** Agreed. Respecting the cap and being clear about what's missing is better than continuing.

**Where the time went:**
- Most of it went into design discussions: the outbox vs a DB callback and Kafka transactions, RBAC vs Azure AD roles, assignment, and the entity review.
- Then the move from rules in the entity to controller → service → repository.
- That design time means the core rules are tested and the architecture is documented, but the API endpoints, auth, Kafka workers and frontend are not built.

**Status and next steps:** see the "Status" section in the README.

**In hindsight:** Building a thin end-to-end slice earlier (submit → approve over REST) and then deepening the design would have left a usable app at the cap.

