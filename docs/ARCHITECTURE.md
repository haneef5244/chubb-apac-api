# Claims Platform — Architecture & Domain Design

> Status: **Draft v1 — for review before domain implementation**

## 1. Scope (what we build, what we deliberately don't)

**In scope — the core claim flow end to end:**

| Actor | Can do |
|---|---|
| **Claimant** | Register / log in (local account) → submit a claim → see its status, timeline and notifications |
| **Claims Officer** | Log in via Azure AD (Entra ID) → see the incoming queue → pick up a claim → approve or reject it |
| **Claims Manager** | Everything an officer can + an overview: workload per officer, claims by status, outstanding exposure |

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
 │   ┌─────────┐   consume   NotificationProjector (BackgroundService)      │
 │   │  Kafka  │ ──────────► writes Notification rows for the claimant      │
 │   └─────────┘                                                            │
 └───────────────────────────────┬──────────────────────────────────────────┘
                                 ▼
                             PostgreSQL
```

### Why one service, not microservices
- The domain is small and highly cohesive: every operation touches the `Claim` aggregate. Splitting it would mean distributed transactions or eventual consistency on the core write path for no benefit.
- 2–3 hour budget: a second service costs time on plumbing, not domain.
- Boundaries are still drawn **in code** (Domain / Infrastructure / Api), and the Kafka consumer is already decoupled — notifications or reporting could be extracted into their own service by moving the consumer, without touching the claims write path.

### REST vs Kafka — the rule
**REST for anything a user is waiting on; Kafka for consequences of a state change.**

| Operation | Transport | Why |
|---|---|---|
| Register / login | REST | Synchronous by nature |
| Submit claim | REST | Claimant needs the claim number back immediately; validation errors must be shown inline |
| Pick up / approve / reject | REST | Must be validated against current state *now* (two officers racing → 409 Conflict) |
| Read queues, claim detail, overview | REST | Queries |
| `ClaimSubmitted`, `ClaimAssigned`, `ClaimApproved`, `ClaimRejected` | **Kafka** (`claims.events`, key = claimId) | Fan-out side effects that tolerate seconds of delay: claimant notifications today; email/SMS, payments, fraud checks, BI tomorrow — added as new consumers without changing the claims service |

**Transactional outbox:** a state change and its event are written in the *same* DB transaction; a background publisher ships outbox rows to Kafka. This avoids the dual-write problem (DB committed but Kafka publish failed, or vice-versa). Delivery is at-least-once, so consumers are idempotent (dedupe on event id).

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
| ActorType | Claimant \| Staff |
| ActorId | Guid |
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
              pick up (officer)              approve (assigned officer / manager)
 Submitted ──────────────────► UnderReview ─────────────────────────────► Approved
                                    │
                                    └────────────────────────────────────► Rejected
                                     reject (reason required)
```

Rules enforced inside `Claim` (not in endpoints), so they are unit-testable:
- Only `Submitted` claims can be picked up; picking up assigns the officer.
- Only the **assigned officer** or a **manager** can decide.
- Approve: `0 < ApprovedAmount ≤ ClaimedAmount`. Reject: reason required.
- `Approved` / `Rejected` are terminal.
- Every transition appends a `ClaimStatusChange` and raises a domain event → outbox.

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
| POST | `/api/staff/claims/{id}/pick-up` | Officer / Manager |
| POST | `/api/staff/claims/{id}/approve` · `/reject` | Assigned officer / Manager |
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
1. Which six markets? (Assumed SG, HK, MY, TH, ID, AU.)
2. Can a manager decide claims directly, or only oversee? (Assumed: can decide.)
3. Is pick-up self-assignment, or does a manager assign? (Assumed: self-assignment from the queue; manager reassignment is a later feature.)
