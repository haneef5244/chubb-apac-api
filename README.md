# Chubb APAC — Claims Platform

Claimants report motor/property claims and track their progress; claims staff review, approve or reject them; managers see workload and outstanding exposure.

- **Architecture & domain design:** [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- **AI working journal:** [docs/AI_JOURNAL.md](docs/AI_JOURNAL.md)

## Stack
.NET 10 (ASP.NET Core minimal APIs, EF Core) · PostgreSQL 17 · Apache Kafka 4 (KRaft) · Angular (frontend, later)

## Run locally

Prerequisite: Docker. (.NET 10 SDK only needed to run the API outside Docker.)

```bash
# Everything in containers
docker compose up -d --build
curl http://localhost:5087/health
# OpenAPI contract: http://localhost:5087/openapi/v1.json

# Or: infra in Docker, API on the host
docker compose up -d postgres kafka
dotnet run --project backend/src/Claims.Api      # http://localhost:5087
```

## Tests
```bash
dotnet test backend/ClaimsPlatform.slnx
# without a local SDK:
docker run --rm -v "$PWD":/work -w /work/backend mcr.microsoft.com/dotnet/sdk:10.0 dotnet test
```

## Repository layout
```
backend/
  src/Claims.Domain          entities, state machine, domain events (no dependencies)
  src/Claims.Infrastructure  EF Core/Postgres, outbox, Kafka
  src/Claims.Api             HTTP endpoints, auth, background services
  tests/                     domain unit tests, API integration tests
frontend/                    Angular app (later)
docs/                        architecture, AI journal
docker-compose.yml
```
