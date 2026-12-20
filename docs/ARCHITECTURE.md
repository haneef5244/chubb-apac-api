# Claims Platform — Architecture & Domain Design

> Status: **v3: users & RBAC model decided; ready for domain implementation**

## 1. Scope (what we build, what we deliberately don't)

**In scope: the core claim flow end to end.**

| Actor | Can do |
|---|---|
| **Claimant** | Register / log in (local account) → submit a claim → see its status, timeline and notifications |
| **Claims Officer** | Log in via Azure AD (Entra ID) → see claims auto-assigned to them → approve or reject |
| **Claims Manager** | Approve/reject **any** claim (e.g. officer on leave, high-value), grant staff roles, and an overview: workload per officer, claims by status, unassigned claims, outstanding exposure |

**Out of scope (named so the cut is explicit; candidates for "more time"):**
- "Request more information" loop (adds `InfoRequested` state + claimant document upload)
- Settlement / payment after approval; negotiating the amount with the claimant (partial approval itself **is** in scope)
- Policies: no policy number is captured or validated (needs the policy administration system: policy exists, active on incident date, covers the claim type, claimant is the policyholder)
- Document/photo uploads, fraud scoring, FX conversion across markets
- Email/SMS delivery (notifications are in-app only)
- Admin UI for editing the role → permission mapping (it's seeded; see §6)

## 2. Architecture

**One deployable .NET service (modular monolith) + Postgres + Kafka.**

```
 ┌──────────────── Angular SPA (one app, permission-based areas) ───────────┐
 │   claimant pages (local JWT)          staff pages (Azure AD token, MSAL) │
 └───────────────────────────────┬──────────────────────────────────────────┘
                                 │ REST / JSON  (OpenAPI contract)
 ┌───────────────────────────────▼──────────────────────────────────────────┐
 │ Claims.Api  (ASP.NET Core controllers)                                   │
 │   AuthN: 2 JWT schemes (local | Azure AD), selected by token issuer      │
 │   AuthZ: RBAC — permissions loaded from DB per request                   │
 │   Controller → ClaimService (rules) → repos/EF ──┐                       │
 │                                                    │ same DB transaction │
 │   OutboxPublisher (BackgroundService) ◄── outbox ◄─┘                     │
 │        │                                                                 │
 │        ▼ publish                                                         │
 │   ┌─────────┐   consume   ClaimAssigner (BackgroundService)              │
 │   │  Kafka  │ ──────────► ClaimSubmitted → assign least-loaded officer   │
 │   │         │                                                            │
 │   │         │ ──────────► NotificationProjector (BackgroundService)      │
 │   └─────────┘             writes Notification rows (claimants + staff)   │
 └───────────────────────────────┬──────────────────────────────────────────┘
                                 ▼
                             PostgreSQL
```

### Why one service, not microservices
- The domain is small and highly cohesive: every operation touches a claim. Splitting it would mean distributed transactions or eventual consistency on the core write path for no benefit.
- 2–3 hour budget: a second service costs time on plumbing, not domain.
- Boundaries are still drawn **in code** (Domain / Infrastructure / Api), and the Kafka consumers are already decoupled. Notifications or reporting could be extracted into their own service by moving a consumer, without touching the claims write path.

### Where the background workers run (known risk)
`OutboxPublisher`, `ClaimAssigner` and `NotificationProjector` run as `BackgroundService`s **inside the API process** for now, so a single `docker compose up` starts everything.

This is a deliberate shortcut, not the target design:
- A crash or memory leak in a worker takes the API down. The API is the part that must stay up.
- Workers and request handling compete for CPU, memory and the DB connection pool.
- They can't be scaled independently.

**Planned enhancement:** move the workers into a separate `Claims.Worker` host (`dotnet new worker`), deployed and scaled on its own. The worker code lives in `Claims.Infrastructure`, so this is a new host project, not a rewrite. See §10.

### REST vs Kafka — the rule
**REST for anything a user is waiting on; Kafka for consequences of a state change.**

| Operation | Transport | Why |
|---|---|---|
| Register / login | REST | Synchronous by nature |
| Submit claim | REST | Claimant needs the claim number back immediately; validation errors must be shown inline |
| Approve / reject | REST | Must be validated against current state *now* (officer and manager racing → 409 Conflict) |
| Grant staff roles | REST | Manager action, immediate result |
| Read queues, claim detail, overview | REST | Queries |
| **Officer assignment** | **Kafka** (`ClaimAssigner` consumes `ClaimSubmitted`) | Nobody is waiting on it; keeps submission fast; this is the system's "async claims processing" step |
| `ClaimSubmitted`, `ClaimAssigned`, `ClaimApproved`, `ClaimRejected` | **Kafka** (`claims.events`, key = claimId) | Fan-out side effects that tolerate seconds of delay: assignment and user notifications today; email/SMS, payments, fraud checks, BI tomorrow. Added as new consumers without changing the claims service |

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
| `ClaimSubmitted` | Claimant submits | API `POST /api/claims` | Market, Type, ClaimedAmount, Currency |
| `ClaimAssigned` | Officer assigned | `ClaimAssigner` | OfficerId |
| `ClaimApproved` | Officer/manager approves | API `/approve` | ApprovedAmount, Currency, DecidedById, Note |
| `ClaimRejected` | Officer/manager rejects | API `/reject` | Reason, DecidedById |

Every event also carries ClaimId, ClaimNumber and ClaimantId, so consumers (e.g. notifications) don't need to look the claim up.

Envelope on every message: `eventId` (= outbox row id, used for dedupe), `type`, `claimId`, `occurredAt`, `payload`.

**Workers**

| Worker | Kafka role | Consumer group | Handles → writes |
|---|---|---|---|
| `OutboxPublisher` | **Only producer** | — | Unpublished outbox rows → `claims.events` |
| `ClaimAssigner` | Consumer | `claims-assigner` | `ClaimSubmitted` → claim update + `ClaimAssigned` outbox row |
| `NotificationProjector` | Consumer | `claims-notifications` | `ClaimAssigned` → claimant + assigned officer; `ClaimApproved` / `ClaimRejected` → claimant. Writes `Notification` rows |

Nothing writes to Kafka directly, consumers included: every event goes through the outbox. Each consumer group receives every message and acts only on the types it handles.

**Producer config:** `EnableIdempotence = true`, `Acks = All` (the broker acks only once the leader and all in-sync replicas have stored the message). `await ProduceAsync(...)` completes when the broker's ack arrives; only then is `PublishedAt` set. On a failed produce the batch stops, so per-claim order is preserved.

**Delivery guarantees:** at-least-once end to end, with duplicates absorbed.

| Duplicate source | Handling |
|---|---|
| Publisher crashes after the ack, before setting `PublishedAt` | Consumers dedupe by `eventId` |
| Producer network retry | Idempotent producer: broker drops it |
| Consumer crashes after its DB write, before committing the offset | `ClaimAssigner`: claim no longer `Submitted`, so skip. `NotificationProjector`: unique `(SourceEventId, UserId)` |

### Frontend ↔ backend contract
Backend is the source of truth: OpenAPI is generated from the API (`/openapi/v1.json`) and the Angular client/types are generated from that document. No hand-written DTOs on the frontend.

## 3. Core Entities

```mermaid
erDiagram
    users ||--o{ user_roles : "has"
    roles ||--o{ user_roles : "granted via"
    roles ||--o{ role_permissions : "grants"
    permissions ||--o{ role_permissions : "granted via"

    users ||--o{ claims : "submits (claimant)"
    users |o--o{ claims : "assigned (officer)"
    users |o--o{ claims : "decides (officer/manager)"
    claims ||--o{ claim_status_changes : "history"

    users ||--o{ notifications : "receives"
    claims ||--o{ notifications : "about"

    users {
        uuid id PK
        int identity_provider "Local | AzureAd"
        string email "UK with identity_provider"
        string display_name
        string phone_number "nullable"
        string password_hash "nullable, Local only"
        string external_subject_id "nullable, UK, AzureAd oid"
        timestamptz created_at
        timestamptz last_seen_at
    }
    roles {
        int id PK
        string name UK "Claimant | Officer | Manager"
    }
    permissions {
        int id PK
        string name UK "e.g. claims.decide-any"
    }
    user_roles {
        uuid user_id PK,FK
        int role_id PK,FK
        uuid assigned_by_id FK "nullable"
        timestamptz assigned_at
    }
    role_permissions {
        int role_id PK,FK
        int permission_id PK,FK
    }
    claims {
        uuid id PK
        string claim_number UK "from claim_number_seq"
        uuid claimant_id FK
        int market
        int type "Motor | Property"
        date incident_date
        string incident_description
        decimal claimed_amount
        string currency
        int status "Submitted | UnderReview | Approved | Rejected"
        uuid assigned_officer_id FK "nullable"
        timestamptz assigned_at "nullable"
        decimal approved_amount "nullable"
        string decision_reason "nullable"
        uuid decided_by_id FK "nullable"
        timestamptz submitted_at "indexed"
        timestamptz decided_at "nullable"
        xid xmin "concurrency (system column)"
    }
    claim_status_changes {
        uuid id PK
        uuid claim_id FK
        int from_status "nullable"
        int to_status
        int actor_type "Claimant | Staff | System"
        uuid actor_id "nullable"
        string note "nullable"
        timestamptz occurred_at
    }
    notifications {
        uuid id PK
        uuid user_id FK
        uuid claim_id FK
        string message
        uuid source_event_id "UK with user_id"
        timestamptz created_at
        timestamptz read_at "nullable"
    }
    outbox_messages {
        uuid id PK "= event id"
        string type
        uuid key "claim id"
        jsonb payload
        timestamptz occurred_at
        timestamptz published_at "nullable"
    }
```

`outbox_messages` has no relationships: it's infrastructure, and its `id` reaches `notifications.source_event_id` only as a value inside the Kafka message.

### Identity & access

#### users  *(one table for everyone: identity and the anchor for roles)*
| Field | Type | Notes |
|---|---|---|
| Id | Guid | |
| IdentityProvider | `Local \| AzureAd` | how the user logs in: `Local` = our email/password (claimants); `AzureAd` = Microsoft sign-in (staff) |
| Email | string | unique per provider: `(IdentityProvider, Email)` |
| DisplayName | string | for AzureAd: refreshed from the token on every login |
| PhoneNumber | string? | |
| PasswordHash | string? | `Local` only (ASP.NET `PasswordHasher`, PBKDF2) |
| ExternalSubjectId | string? | `AzureAd` only: the token's `oid`; unique |
| CreatedAt, LastSeenAt | DateTimeOffset | |

- DB check constraint: `Local` ⇒ `PasswordHash` set; `AzureAd` ⇒ `ExternalSubjectId` set.
- **Accounts are never linked by email.** An employee can be a claimant (personal account) and staff (Azure AD) as two separate users. Azure AD users are matched by `oid` only.
- We store our own `IdentityProvider` label, not the token's `iss`. The issuer is config (one tenant assumed); a `TenantId` column would be added if APAC turned out to use one Azure AD tenant per country.

Why one table: roles attach to one place, and a claim's claimant, assigned officer and decider all reference the same table.

**No profile tables for now.** The claim flow comes first, so `users` holds everything we need: name, email, phone. When user-type-specific details are needed, they go in 1:1 profile tables (`claimant_profiles`: date of birth, address; `staff_profiles`: employee id, department, market) rather than nullable columns on `users`. See §10.

#### roles, permissions, role_permissions, user_roles  *(RBAC)*
- `roles`: Id, Name (`Claimant`, `Officer`, `Manager`). **Flat**: no hierarchy; Manager is granted Officer's permissions explicitly.
- `permissions`: Id, Name (below).
- `role_permissions`: RoleId, PermissionId. **Seeded via EF migration**; changes go through code review.
- `user_roles`: UserId, RoleId, AssignedById?, AssignedAt. Many-to-many, so a user can hold several roles later.

| Permission | Claimant | Officer | Manager |
|---|---|---|---|
| `claims.submit` | ✅ | | |
| `claims.view-own` | ✅ | | |
| `notifications.view-own` | ✅ | ✅ | ✅ |
| `claims.view-all` | | ✅ | ✅ |
| `claims.decide-assigned` | | ✅ | ✅ |
| `claims.decide-any` | | | ✅ |
| `overview.view` | | | ✅ |
| `staff.manage` | | | ✅ |

Role rules (enforced in the domain):
- `Claimant` only for `Local` users; `Officer` / `Manager` only for `AzureAd` users. A claimant can never be granted staff access.
- Registration assigns `Claimant` automatically.
- **Staff get no roles on first login** (no access by default). A manager grants roles. The first manager is seeded from config.

### Claims

#### claims  *(plain data; the rules live in `ClaimService`)*
| Field | Type | Notes |
|---|---|---|
| Id | Guid | |
| ClaimNumber | string | e.g. `SG-MTR-2026-000123`, unique index. Market, type, year + `nextval('claim_number_seq')`: one global sequence (unique, never blocks; numbers may have gaps and aren't consecutive per market). Formatted by the domain |
| ClaimantId | Guid | FK → users |
| Market | enum | six countries; placeholder codes SG, HK, MY, TH, ID, AU |
| Type | enum | Motor, Property |
| IncidentDate | DateOnly | must not be in the future, judged by the **market's local date** (APAC is ahead of UTC) |
| IncidentDescription | string | |
| ClaimedAmount | decimal(18,2) | > 0 |
| Currency | string(3) | ISO-4217, **derived from Market** (not user input); stored for simple reads and to preserve the currency at submission |
| Status | enum | `Submitted \| UnderReview \| Approved \| Rejected` |
| AssignedOfficerId | Guid? | FK → users |
| AssignedAt | DateTimeOffset? | tie-break for least-loaded assignment; workload metrics |
| ApprovedAmount | decimal? | set on approval; **partial approval allowed**: 0 < amount ≤ ClaimedAmount |
| DecisionReason | string? | mandatory on rejection |
| DecidedById | Guid? | FK → users: the officer **or manager** who decided |
| SubmittedAt | DateTimeOffset | indexed: sort key for staff work lists (oldest first), claim age |
| DecidedAt | DateTimeOffset? | time to decision = DecidedAt − SubmittedAt |
| Version | `xmin` | optimistic concurrency |

**Current state vs history:** `claims` holds the current state, *including* the latest assignment and decision (`AssignedAt`, `DecidedById`, `DecidedAt`, `DecisionReason`), even though `claim_status_changes` also records them. This is deliberate denormalisation:
- reads (detail, work lists, overview) never have to search the history, which grows once loops like "request more information" exist
- the two can't drift, because `ClaimService` writes both in one transaction. Entities have public setters, so the convention is: claims change only through `ClaimService`

State changes only through `ClaimService` (Claims.Application). Every method follows the same steps: load → check rules → update fields + add a timeline entry → queue an event (`IOutbox`) → `IUnitOfWork.SaveChangesAsync` (one transaction: claim, timeline and outbox row commit together).

```csharp
Task<Claim> SubmitAsync(Guid claimantId, ClaimDetails details);                       // → Submitted
Task<AssignmentResult> AssignAsync(Guid claimId);                                    // Submitted → UnderReview (ClaimAssigner)
Task<Claim> ApproveAsync(Guid claimId, Decider decider, decimal amount, string? note); // UnderReview → Approved
Task<Claim> RejectAsync(Guid claimId, Decider decider, string reason);                 // UnderReview → Rejected
// claimantId comes from the login token. Decider = (UserId, CanDecideAny, CanDecideAssigned),
// built from the caller's permissions. AssignAsync is idempotent (AlreadyAssigned) and returns
// NoOfficerAvailable instead of throwing, so the worker can pause.
// Errors: DomainValidationException → 400, DomainForbiddenException → 403, NotFoundException → 404,
// InvalidStateTransitionException / ConcurrencyConflictException → 409
```

#### claim_status_changes  *(append-only timeline: the claimant's "progress")*
| Field | Type |
|---|---|
| Id, ClaimId | Guid |
| FromStatus | enum? (null on submission) |
| ToStatus | enum |
| ActorType | `Claimant \| Staff \| System` (System = auto-assignment) |
| ActorId | Guid? (null for System) |
| Note | string? |
| OccurredAt | DateTimeOffset |

#### notifications  *(read model for all users: written only by `NotificationProjector`, read by the API)*
| Field | Type |
|---|---|
| Id, UserId (recipient: any user), ClaimId | Guid |
| Message | string |
| SourceEventId | Guid: the event's id (= `OutboxMessage.Id`, carried as `eventId`). Not a FK. Unique with `UserId`: one notification per event per recipient |
| CreatedAt, ReadAt? | DateTimeOffset |

#### outbox_messages  *(infrastructure, not domain)*
Id (= event id), Type, Key (claimId), Payload (jsonb), OccurredAt, PublishedAt?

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
- Deciding requires `claims.decide-any`, **or** `claims.decide-assigned` and being the assigned officer.
- Approve: `0 < ApprovedAmount ≤ ClaimedAmount`. Reject: reason required.
- `Approved` / `Rejected` are terminal.
- Every transition appends a `ClaimStatusChange` and raises a domain event → outbox.

### Auto-assignment
- **Trigger:** `ClaimAssigner` consumes `ClaimSubmitted` from Kafka.
- **Eligible:** users holding the `Officer` role (managers are not in the rotation; staff without a role never are).
- **Strategy: least-loaded.** The officer with the fewest `UnderReview` claims; ties go to the officer whose latest `AssignedAt` is oldest.
- **Market is ignored:** any officer can be assigned any market's claim (the brief doesn't require market matching). Market-aware routing is a future enhancement.
- **Idempotent:** if the claim is no longer `Submitted` (event redelivered), the consumer skips it.
- **No officer available: pause, don't skip.**
  - Before consuming, `ClaimAssigner` checks whether any officer exists. If none, it calls `consumer.Pause()` and re-checks every ~10s, then `Resume()`s once a manager has granted someone the `Officer` role.
  - The claim waits as `Submitted` / unassigned in the DB and is visible in the manager overview as "unassigned".
  - Uses `Pause()` instead of just not calling `Consume()`: a consumer that stops polling for longer than `max.poll.interval.ms` (5 min) is evicted from the group and triggers a rebalance. A paused consumer keeps polling and stays in the group.
  - If officers disappear between the check and the assignment, the consumer doesn't commit and pauses again.
  - Pausing only stalls the `claims-assigner` group; notifications are a separate group and keep flowing.
  - Valid because "is there an officer?" has the same answer for every claim (all officers cover all markets). See the market-aware caveat in §10.

## 5. Liability exposure (manager overview)

- **Outstanding exposure** = Σ `ClaimedAmount` of claims in `Submitted` + `UnderReview`: the reserve-style figure for claims not yet decided.
- **Approved liability** = Σ `ApprovedAmount` of `Approved` claims (not yet settled; settlement is out of scope).
- Grouped **by market/currency**. No FX conversion: summing SGD with AUD would be wrong, so we don't.
- Also: counts by status, open claims per officer (workload), unassigned claims, staff awaiting a role, average time-to-decision.
- Computed with SQL aggregates on read. At scale this becomes a read model projected from `claims.events`.

## 6. Authentication & Authorization

**Azure AD authenticates staff; our app authorizes everyone (RBAC).** Organisations often don't have a clean role mapping in Azure AD, so roles and permissions live in our DB where the mapping is explicit.

### Authentication
| | Claimant (`Local`) | Staff (`AzureAd`) |
|---|---|---|
| Sign-up | `POST /api/auth/register` | None. IT creates them in Azure AD; our `users` row is created on first login |
| Who checks the password | Our API (`PasswordHash`) | Microsoft (we never see it; MFA per their policy) |
| Token | JWT signed by our API (`iss = claims-api`, `sub = users.Id`, 1h) | Azure AD token (`oid`, name, email), validated via `Microsoft.Identity.Web` |
| Angular | Login form | MSAL redirect; silent token refresh |

- **Which validator:** a policy scheme reads the token's `iss` (without trusting it) and forwards to `LocalJwt` or `AzureAd`. That validator then checks signature, expiry, audience (and tenant).
- **Which user:**
  - `LocalJwt`: `users.Id = sub`.
  - `AzureAd`: `users.ExternalSubjectId = oid`. Refresh name/email on each login.

### Flows
1. **Claimant registration:** validate → hash password → one tx: `users` (Local) + `user_roles(Claimant)` → return our JWT (logged in straight away). Duplicate `(Local, email)` → 409.
2. **Claimant login:** look up by `(Local, email)` → verify hash → JWT. Unknown email and wrong password both return the same 401 "Invalid email or password".
3. **Staff first login:** Microsoft sign-in → `GET /api/me` → not found by `oid` → insert `users` (AzureAd, from token claims), **no roles** → `permissions: []` → Angular shows "Access pending". If the email/oid is in the bootstrap-manager config, `Manager` is granted instead (solves the first-manager problem).
4. **Manager grants a role:** `PUT /api/manager/staff/{id}/roles` with `{ roles }`. Checks: target is `AzureAd`, roles are staff roles. Replaces `user_roles` (recording `AssignedById`).

### Authorization (every request)
```
token → validator by iss → valid? (else 401) → resolve user → load permissions from DB
      → endpoint requires a permission? (else 403) → domain check, e.g. assigned officer (else 403)
```
- Permissions are loaded per request (`user_roles → role_permissions`) by an `IClaimsTransformation` and added to the `ClaimsPrincipal`. **Not cached:** a single indexed join; role changes take effect immediately. See §10 for the scaling design.
- Permissions are **not** put in our JWT: they would go stale until the token expires.
- Endpoints check **permissions, never role names** (`.RequirePermission("claims.decide-any")`), via a permission-based authorization policy provider.
- Resource rules ("only your assigned claim") are checked in the domain (`Claim.Approve` / `Reject`).
- Claimants only ever query their own claims (filter in the query, not just the route).

### Frontend
- `GET /api/me` returns `{ user, permissions }`. **Permissions, not routes.** Angular owns its routes, each declaring the permission it needs (`data: { permission: 'overview.view' }`), checked by a route guard.
- **401** (not logged in / expired) → login page. **403** (logged in, lacks permission) → "Access denied" page. A staff member with no role → "Access pending" page.
- An HTTP interceptor handles 401/403 from any API call (e.g. a role removed mid-session).
- Guards only control what's shown. **The backend is the authority.**

### Local dev
No Azure AD tenant is assumed. In `Development` only, `POST /api/dev/staff-token` issues a token shaped like Azure AD's (oid, name, email; no roles, since roles come from our DB). Not mapped outside Development.

### Deliberate shortcuts
| Shortcut | Production version |
|---|---|
| Claimant token 1h, no refresh token | Refresh token in httpOnly cookie, rotated |
| No email verification | Verify before activation |
| No rate limiting / lockout on login | ASP.NET rate limiter + lockout after N failures |
| Duplicate registration returns 409 (reveals the email exists) | Always "check your email" |

## 7. API surface (v1)

| Method | Route | Permission |
|---|---|---|
| POST | `/api/auth/register` | anonymous |
| POST | `/api/auth/login` | anonymous |
| GET | `/api/me` | any authenticated user (returns permissions) |
| POST | `/api/claims` | `claims.submit` |
| GET | `/api/claims` · `/api/claims/{id}` | `claims.view-own` (own only; detail includes timeline) |
| GET | `/api/notifications` | `notifications.view-own` (own only, newest first) |
| POST | `/api/notifications/{id}/read` | `notifications.view-own` (own only; sets `ReadAt`) |
| GET | `/api/staff/claims?status=&assignedToMe=` | `claims.view-all` |
| GET | `/api/staff/claims/{id}` | `claims.view-all` |
| POST | `/api/staff/claims/{id}/approve` · `/reject` | `claims.decide-assigned` or `claims.decide-any` (+ domain check) |
| GET | `/api/manager/overview` | `overview.view` |
| GET | `/api/manager/staff` | `staff.manage` (includes staff awaiting a role) |
| PUT | `/api/manager/staff/{id}/roles` | `staff.manage` |
| POST | `/api/dev/staff-token` | Development only |

Errors as RFC 7807 `ProblemDetails`: validation → 400, unauthenticated → 401, missing permission → 403, invalid transition / concurrency → 409.

## 8. Solution layout

Controller → service → repository. Dependencies point inwards: Api → Application → Domain; Infrastructure implements Application's interfaces.

```
backend/
  ClaimsPlatform.slnx
  src/Claims.Domain            plain data: Entities/, Enums/, Events/ (Kafka payloads), Exceptions/. No dependencies
  src/Claims.Application       Services/ (ClaimService: all claim rules), Interfaces/ (repositories, IOutbox, IUnitOfWork), Models/
  src/Claims.Infrastructure    EF Core (Postgres) + migrations, Repositories/, outbox, UnitOfWork, Kafka workers
  src/Claims.Api               controllers, DTOs, auth, exception → ProblemDetails mapping
  tests/Claims.Application.Tests  ClaimService rules, with in-memory fake repositories
  tests/Claims.Api.Tests          API tests; Postgres integration tests (run when CLAIMS_TEST_POSTGRES is set)
frontend/                      Angular (later)
docker-compose.yml             postgres + kafka (+ api)
docs/                          this file, AI_JOURNAL.md
```

Why services live in their own project (not in Api):
- the Kafka workers call the same `ClaimService` (e.g. `AssignAsync`), so moving the workers to a separate `Claims.Worker` host later needs no code moves
- rules are unit-tested without HTTP or a database
- Domain can't accidentally depend on EF or ASP.NET

Trade-off accepted: entities are plain data with public setters, so nothing *stops* other code from changing a claim directly. The convention (only `ClaimService` changes claims) is enforced by review, not the compiler.

## 9. Decisions log (formerly open questions)
1. **Markets:** six countries. The specific countries aren't given; placeholder codes SG, HK, MY, TH, ID, AU.
2. **Managers** can approve/reject any claim, not just oversee.
3. **Assignment:** automatic, least-loaded, market ignored, triggered by a Kafka consumer. See §4.
4. **No officer available at assignment time:** the assigner consumer pauses until an officer exists. See §4.
5. **Roles live in our DB (RBAC), not Azure AD.** Azure AD authenticates only. See §6.
6. **No profile tables** (claimant or staff) for now: the claim flow is the priority. `users` holds name, email and phone.
7. **No permission cache** for now. See §10.

## 10. Future enhancements
- **Split background workers out of the API process** into a `Claims.Worker` service, so a worker crash can't take the API down and each scales independently (see §2).
- **Market-aware assignment:** route claims only to officers of the claim's country. The officer's market would be a field on a new `staff_profiles` table.
  - **Caveat:** this breaks the pause/resume approach. Partitions are keyed by claim id, so HK and SG claims share partitions; pausing for a missing HK officer would block SG claims queued behind it.
  - Switch to a **DB backlog** instead:
    - assign on `ClaimSubmitted` with a market-filtered officer query
    - if no officer matches, commit the offset and leave the claim unassigned (`Submitted`, no officer)
    - a periodic sweep (~1 min) re-runs the same query for unassigned claims
  - No extra event type is needed. (An `OfficerOnboarded` event would only make the retry faster than the sweep.)
- **Manager reassignment** of a claim to another officer.
- **Profile tables (1:1 with `users`):**
  - `claimant_profiles`: date of birth, address.
  - `staff_profiles`: employee id, department, market. Sourced from Azure AD (optional token claims or Microsoft Graph), or entered by a manager when granting a role.
- **Admin UI for the role → permission mapping** (currently seeded via migrations).
- **Permission cache (scaling).** Redis cache-aside: read Redis, on a miss read the DB and write Redis.
  - **Why not in-memory:** each API instance has its own copy, so a role revocation only clears one instance.
  - **Why not "no expiry":** a missed invalidation becomes permanent.
  - **The race:** a reader can write stale permissions back after the manager's delete. Options:
    1. **Readers `SET NX`, manager overwrites with `SET` after commit** (preferred: no locks).
    2. Postgres row locks: readers `SELECT … FOR SHARE` on the `users` row held through their Redis write; the manager takes `FOR UPDATE`. Correct, but every cache miss holds a DB lock across a Redis call.
    3. A Redis distributed lock (`SET lock NX PX` + token-checked release). The lock can expire while a stalled holder is still working; it also makes Redis a dependency for role changes.
  - Redis is never written inside the Postgres transaction (dual-write again); invalidation happens after commit.
  - A TTL (5–15 min) stays as a safety net in every option.
- **Multiple Azure AD tenants** (one per country): add `users.TenantId` and make `(TenantId, ExternalSubjectId)` unique.
