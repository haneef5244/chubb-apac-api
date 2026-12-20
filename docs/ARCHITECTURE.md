# Claims Platform — Architecture & Domain Design

> Status: **v2 — open questions resolved; ready for domain implementation**

## 1. Scope (what we build, what we deliberately don't)

**In scope — the core claim flow end to end:**

| Actor | Can do |
|---|---|
| **Claimant** | Register / log in (local account) → submit a claim → see its status, timeline and notifications |
| **Claims Officer** | Log in via Azure AD (Entra ID) → see claims auto-assigned to them → approve or reject |
| **Claims Manager** | Approve/reject **any** claim (e.g. officer on leave, high-value) + an overview: workload per officer, claims by status, unassigned claims, outstanding exposure |

**Out of scope (named so the cut is explicit — candidates for "more time"):**
- "Request more information" loop (adds `InfoRequested` state + claimant document upload)
- Settlement / payment after approval, partial approvals with negotiation
- Policy validation against a policy admin system (policy number is captured, not verified)
- Document/photo uploads, fraud scoring, FX conversion across markets
- Email/SMS delivery (notifications are in-app only)

## 2. Architecture

**One deployable .NET service (modular monolith) + Postgres + Kafka.**

```
 ┌──────────────── Angular SPA (one app, role-based areas) ─────────────────┐
 │   /claimant/*  (local JWT)            /staff/*  (Azure AD JWT via MSAL)  │
 └───────────────────────────────┬──────────────────────────────────────────┘
                                 │ REST / JSON  (OpenAPI contract)
 ┌───────────────────────────────▼──────────────────────────────────────────┐
 │ Claims.Api  (ASP.NET Core minimal APIs)                                  │
 │   Auth: 2 JWT schemes → "Claimant" (self-issued) | "Staff" (Entra ID)    │
 │   Endpoints → Domain (state machine) → EF Core  ──┐                      │
 │                                                    │ same DB transaction │
 │   OutboxPublisher (BackgroundService) ◄── outbox ◄─┘                     │
 │        │                                                                 │
 │        ▼ publish                                                         │
 │   ┌─────────┐   consume   ClaimAssigner (BackgroundService)              │
 │   │  Kafka  │ ──────────► ClaimSubmitted → assign least-loaded officer   │
 │   │         │                                                            │
 │   │         │ ──────────► NotificationProjector (BackgroundService)      │
 │   └─────────┘             writes Notification rows for the claimant      │
 └───────────────────────────────┬──────────────────────────────────────────┘
                                 ▼
                             PostgreSQL
```

### Why one service, not microservices
- The domain is small and highly cohesive: every operation touches the `Claim` aggregate. Splitting it would mean distributed transactions or eventual consistency on the core write path for no benefit.
- 2–3 hour budget: a second service costs time on plumbing, not domain.
- Boundaries are still drawn **in code** (Domain / Infrastructure / Api), and the Kafka consumer is already decoupled — notifications or reporting could be extracted into their own service by moving the consumer, without touching the claims write path.

### Where the background workers run (known risk)
`OutboxPublisher`, `ClaimAssigner` and `NotificationProjector` run as `BackgroundService`s **inside the API process** for now, so a single `docker compose up` starts everything.

This is a deliberate shortcut, not the target design:
- A crash or memory leak in a worker takes the API down. The API is the part that must stay up.
- Workers and request handling compete for CPU, memory and the DB connection pool.
- They can't be scaled independently.

**Planned enhancement:** move both workers into a separate `Claims.Worker` host (`dotnet new worker`), deployed and scaled on its own. The worker code lives in `Claims.Infrastructure`, so this is a new host project, not a rewrite. See §10.

### REST vs Kafka — the rule
**REST for anything a user is waiting on; Kafka for consequences of a state change.**

| Operation | Transport | Why |
|---|---|---|
| Register / login | REST | Synchronous by nature |
| Submit claim | REST | Claimant needs the claim number back immediately; validation errors must be shown inline |
| Approve / reject | REST | Must be validated against current state *now* (officer and manager racing → 409 Conflict) |
| Read queues, claim detail, overview | REST | Queries |
| **Officer assignment** | **Kafka** (`ClaimAssigner` consumes `ClaimSubmitted`) | Nobody is waiting on it; keeps submission fast; this is the system's "async claims processing" step |
| `ClaimSubmitted`, `ClaimAssigned`, `ClaimApproved`, `ClaimRejected` | **Kafka** (`claims.events`, key = claimId) | Fan-out side effects that tolerate seconds of delay: assignment and claimant notifications today; email/SMS, payments, fraud checks, BI tomorrow — added as new consumers without changing the claims service |

**Transactional outbox:** a state change and its event are written in the *same* DB transaction; a background publisher ships outbox rows to Kafka. This avoids the dual-write problem (DB committed but Kafka publish failed, or vice-versa). Delivery is at-least-once, so consumers are idempotent (dedupe on event id).

Alternatives considered and rejected (details in the AI journal):
- **Publish to Kafka in the request:**
  - inside a DB transaction callback
  - with Kafka transactions
  - with both commits in one try/catch, in either order

  Two independent systems can't commit atomically. Whichever commits first can't be undone if the second fails, crashes skip the catch entirely, and an ambiguous commit can't be safely compensated. Kafka can't recall a committed message either.
- **Approve in a Kafka consumer (command via Kafka):** the officer loses an immediate result, approvals stop when Kafka is down, and the consumer needs its own outbox for the `ClaimApproved` fact anyway.

**Outbox publisher details:**
- **Polling:** reads unpublished rows (`PublishedAt IS NULL`) in `OccurredAt` order and publishes them with key = claimId, so events for one claim stay ordered.
- **Marking published:** sets `PublishedAt` only after the broker acks.
- **Idempotent producer** (`EnableIdempotence = true`): producer retries don't create duplicates in Kafka.
- **Multiple instances:** `SELECT ... FOR UPDATE SKIP LOCKED` lets them run without publishing the same row twice.
- **Cleanup:** published rows older than N days are deleted periodically.
- **Production option:** CDC (Debezium reading the Postgres WAL) instead of polling.

**Consumers:**
- Each consumer has its own consumer group (`claims-assigner`, `claims-notifications`) with independent offsets, so one stalled consumer never blocks another.
- Auto-commit is off; offsets are committed explicitly after processing.

### Kafka: topic, events, producer, consumers

**Topic:** `claims.events`. There is one topic, with key = `ClaimId`, so all events for a claim land on the same partition and are read in order (`Submitted → Assigned → Approved`). 3 partitions locally. The broker is the `kafka` container in docker-compose (single node, KRaft mode).

**Event types**

| Event | Produced when | Written (to outbox) by | Payload |
|---|---|---|---|
| `ClaimSubmitted` | Claimant submits | API `POST /api/claims` | ClaimNumber, ClaimantId, Market, Type, ClaimedAmount, Currency |
| `ClaimAssigned` | Officer assigned | `ClaimAssigner` | OfficerId, OfficerName |
| `ClaimApproved` | Officer/manager approves | API `/approve` | ApprovedAmount, DecidedBy |
| `ClaimRejected` | Officer/manager rejects | API `/reject` | Reason, DecidedBy |

Envelope on every message: `eventId` (= outbox row id, used for dedupe), `type`, `claimId`, `occurredAt`, `payload`.

**Workers**

| Worker | Kafka role | Consumer group | Handles → writes |
|---|---|---|---|
| `OutboxPublisher` | **Only producer** | — | Unpublished outbox rows → `claims.events` |
| `ClaimAssigner` | Consumer | `claims-assigner` | `ClaimSubmitted` → claim update + `ClaimAssigned` outbox row |
| `NotificationProjector` | Consumer | `claims-notifications` | `ClaimAssigned` / `ClaimApproved` / `ClaimRejected` → `Notification` rows |

Nothing writes to Kafka directly, consumers included: every event goes through the outbox. Each consumer group receives every message and acts only on the types it handles.

**Producer config:** `EnableIdempotence = true`, `Acks = All` (the broker acks only once the leader and all in-sync replicas have stored the message). `await ProduceAsync(...)` completes when the broker's ack arrives; only then is `PublishedAt` set. On a failed produce the batch stops, so per-claim order is preserved.

**Delivery guarantees:** at-least-once end to end, with duplicates absorbed.

| Duplicate source | Handling |
|---|---|
| Publisher crashes after the ack, before setting `PublishedAt` | Consumers dedupe by `eventId` |
| Producer network retry | Idempotent producer: broker drops it |
| Consumer crashes after its DB write, before committing the offset | `ClaimAssigner`: claim no longer `Submitted`, so skip. `NotificationProjector`: unique `SourceEventId` |

### Frontend ↔ backend contract
Backend is the source of truth: OpenAPI is generated from the API (`/openapi/v1.json`) and the Angular client/types are generated from that document — no hand-written DTOs on the frontend.

## 3. Core Entities

Kept deliberately small — five tables plus the outbox.

```
Claimant 1 ──── * Claim * ──── 0..1 StaffMember (assigned officer)
                    │
                    ├── * ClaimStatusChange   (timeline / audit trail)
                    │
Claimant 1 ──── * Notification * ──── 1 Claim
```

### Claimant  *(local account — registers in our app)*
| Field | Type | Notes |
|---|---|---|
| Id | Guid | |
| Email | string | unique, login id |
| PasswordHash | string | ASP.NET Core `PasswordHasher` (PBKDF2) |
| FullName | string | |
| PhoneNumber | string? | |
| CreatedAt | DateTimeOffset | |

### StaffMember  *(identity lives in Azure AD — we only keep a local shadow)*
| Field | Type | Notes |
|---|---|---|
| Id | Guid | |
| AzureAdObjectId | string | unique — the `oid` claim from the Entra token |
| DisplayName, Email | string | refreshed from token claims on each login |
| Role | enum `Officer \| Manager` | from Entra **app roles** in the token, not managed by us |
| LastSeenAt | DateTimeOffset | |

No registration endpoint for staff: the record is **upserted just-in-time** on first authenticated request. Why keep a local row at all? Claims need a stable FK for "assigned officer", and the manager overview needs names without calling Graph.

### Claim  *(the aggregate root — owns all state-transition rules)*
| Field | Type | Notes |
|---|---|---|
| Id | Guid | |
| ClaimNumber | string | human-friendly, e.g. `SG-MTR-2026-000123` |
| ClaimantId | Guid | FK |
| PolicyNumber | string | captured, not verified (out of scope) |
| Market | enum | SG, HK, MY, TH, ID, AU *(assumed six — to confirm)* |
| Type | enum | Motor, Property |
| IncidentDate | DateOnly | must not be in the future |
| IncidentDescription | string | |
| ClaimedAmount | decimal | > 0 |
| Currency | string | ISO-4217, derived from market |
| Status | enum | see state machine |
| AssignedOfficerId | Guid? | FK → StaffMember |
| ApprovedAmount | decimal? | set on approval, ≤ ClaimedAmount |
| DecisionReason | string? | mandatory on rejection |
| SubmittedAt, DecidedAt | DateTimeOffset / ? | DecidedAt drives "time to decision" |
| Version | concurrency token | optimistic locking (Postgres `xmin`) |

### ClaimStatusChange  *(append-only timeline — what the claimant sees as "progress")*
| Field | Type |
|---|---|
| Id, ClaimId | Guid |
| FromStatus | enum? (null on submission) |
| ToStatus | enum |
| ActorType | Claimant \| Staff \| System (auto-assignment) |
| ActorId | Guid? (null for System) |
| Note | string? |
| OccurredAt | DateTimeOffset |

### Notification  *(written by the Kafka consumer — in-app "progress update")*
| Field | Type |
|---|---|
| Id, ClaimantId, ClaimId | Guid |
| Message | string |
| SourceEventId | Guid — unique, makes the consumer idempotent |
| CreatedAt, ReadAt? | DateTimeOffset |

### OutboxMessage  *(infrastructure, not domain)*
Id, Type, Key (claimId), Payload (jsonb), OccurredAt, PublishedAt?

## 4. Claim State Machine

```
            auto-assign (ClaimAssigner)       approve (assigned officer / any manager)
 Submitted ──────────────────────────► UnderReview ─────────────────────────────────► Approved
                                           │
                                           └────────────────────────────────────────► Rejected
                                            reject (reason required)
```

Rules enforced inside `Claim` (not in endpoints), so they are unit-testable:
- Only `Submitted` claims can be assigned; assignment sets the officer and moves to `UnderReview`.
- Only the **assigned officer** or **any manager** can decide.
- Approve: `0 < ApprovedAmount ≤ ClaimedAmount`. Reject: reason required.
- `Approved` / `Rejected` are terminal.
- Every transition appends a `ClaimStatusChange` and raises a domain event → outbox.

### Auto-assignment
- **Trigger:** `ClaimAssigner` consumes `ClaimSubmitted` from Kafka.
- **Strategy: least-loaded.** The active officer with the fewest `UnderReview` claims; ties go to the officer assigned least recently.
- **Market is ignored:** any officer can be assigned any market's claim (the brief doesn't require market matching). Market-aware routing is a future enhancement.
- **Idempotent:** if the claim is no longer `Submitted` (event redelivered), the consumer skips it.
- **No officer available: pause, don't skip.**
  - Before consuming, `ClaimAssigner` checks whether any active officer exists. If none, it calls `consumer.Pause()` and re-checks every ~10s, then `Resume()`s once an officer has logged in (JIT `StaffMember` creation).
  - The claim waits as `Submitted` / unassigned in the DB and is visible in the manager overview as "unassigned".
  - Uses `Pause()` instead of just not calling `Consume()`: a consumer that stops polling for longer than `max.poll.interval.ms` (5 min) is evicted from the group and triggers a rebalance. A paused consumer keeps polling and stays in the group.
  - If officers disappear between the check and the assignment, the consumer doesn't commit and pauses again.
  - Pausing only stalls the `claims-assigner` group; notifications are a separate group and keep flowing.
  - Valid because "is there an officer?" has the same answer for every claim (all officers cover all markets). See the market-aware caveat in §10.

## 5. Liability exposure (manager overview)

- **Outstanding exposure** = Σ `ClaimedAmount` of claims in `Submitted` + `UnderReview` — the reserve-style figure for claims not yet decided.
- **Approved liability** = Σ `ApprovedAmount` of `Approved` claims (not yet settled — settlement is out of scope).
- Grouped **by market/currency** — no FX conversion; summing SGD with AUD would be wrong, so we don't.
- Also: counts by status, open claims per officer (workload), average time-to-decision.
- Computed with SQL aggregates on read. At scale this becomes a read model projected from `claims.events`.

## 6. Authentication & Authorization

| | Claimant | Staff |
|---|---|---|
| Identity provider | Our API (email + password) | Azure AD / Entra ID |
| Token | JWT signed by the API | Entra access token (validated via `Microsoft.Identity.Web`) |
| Roles | `Claimant` | Entra app roles `Claims.Officer`, `Claims.Manager` |
| Angular | Login form | MSAL redirect |

Two JWT bearer schemes; a policy scheme selects by token issuer. Authorization policies: `ClaimantOnly`, `StaffOnly`, `ManagerOnly`. Claimants can only read their own claims (enforced in the query, not just the route).

**Local dev:** no Entra tenant is assumed, so in `Development` only a `POST /api/dev/staff-token` endpoint issues a staff token with the same claim shape (oid, name, roles). It is not mapped outside Development.

## 7. API surface (v1)

| Method | Route | Who |
|---|---|---|
| POST | `/api/auth/register` | anonymous |
| POST | `/api/auth/login` | anonymous |
| POST | `/api/claims` | Claimant |
| GET | `/api/claims` · `/api/claims/{id}` | Claimant (own only, detail includes timeline) |
| GET | `/api/notifications` | Claimant |
| GET | `/api/staff/claims?status=&assignedToMe=` | Staff |
| GET | `/api/staff/claims/{id}` | Staff |
| POST | `/api/staff/claims/{id}/approve` · `/reject` | Assigned officer / any Manager |
| GET | `/api/manager/overview` | Manager |

Errors as RFC 7807 `ProblemDetails`; invalid transitions → 409, validation → 400.

## 8. Solution layout

```
backend/
  ClaimsPlatform.slnx
  src/Claims.Domain          entities, enums, state machine, domain events — no dependencies
  src/Claims.Infrastructure  EF Core (Postgres), outbox, Kafka producer/consumer
  src/Claims.Api             endpoints, auth, DI, background services
  tests/Claims.Domain.Tests  state machine unit tests
  tests/Claims.Api.Tests     endpoint/integration tests
frontend/                    Angular (later)
docker-compose.yml           postgres + kafka (+ api)
docs/                        this file, AI_JOURNAL.md
```

No separate "Application" layer / MediatR: endpoints call the aggregate and `DbContext` directly. At this size the extra layer is ceremony; it's an easy refactor if handlers grow.

## 9. Open questions / assumptions to confirm
1. **Markets:** six countries (decided). The specific countries aren't given; placeholder codes SG, HK, MY, TH, ID, AU.
2. **Managers** can approve/reject any claim, not just oversee (decided).
3. **Assignment:** automatic, least-loaded, market ignored, triggered by a Kafka consumer (decided). See §4.
4. **No officer available at assignment time:** the assigner consumer pauses until an officer exists (decided). See §4.

## 10. Future enhancements
- **Split background workers out of the API process** into a `Claims.Worker` service, so a worker crash can't take the API down and each scales independently (see §2).
- **Market-aware assignment:** route claims only to officers of the claim's country. Market would come from Entra (group or user attribute in the token).
  - **Caveat:** this breaks the pause/resume approach. Partitions are keyed by claim id, so HK and SG claims share partitions; pausing for a missing HK officer would block SG claims queued behind it.
  - Switch to a **DB backlog** instead:
    - assign on `ClaimSubmitted` with a market-filtered officer query
    - if no officer matches, commit the offset and leave the claim unassigned (`Submitted`, no officer)
    - a periodic sweep (~1 min) re-runs the same query for unassigned claims
  - No extra event type is needed. (An `OfficerOnboarded` event would only make the retry faster than the sweep.)

- **Manager reassignment** of a claim to another officer.
