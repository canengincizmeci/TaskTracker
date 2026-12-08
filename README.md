# TaskTracker

**A full-stack work management and collaboration platform with consent-aware data engineering, product analytics, and asynchronous event processing.**

[![Validate](https://github.com/canengincizmeci/TaskTracker/actions/workflows/validate.yml/badge.svg?branch=master)](https://github.com/canengincizmeci/TaskTracker/actions/workflows/validate.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![React 19](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=111)](https://react.dev/)
[![TypeScript](https://img.shields.io/badge/TypeScript-6-3178C6?logo=typescript&logoColor=white)](https://www.typescriptlang.org/)
[![PostgreSQL](https://img.shields.io/badge/PostgreSQL-16-4169E1?logo=postgresql&logoColor=white)](https://www.postgresql.org/)
[![RabbitMQ](https://img.shields.io/badge/RabbitMQ-4-FF6600?logo=rabbitmq&logoColor=white)](https://www.rabbitmq.com/)
[![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](https://www.docker.com/)

**Live application:** [canncodehub.com](https://canncodehub.com)

> **Release status:** The repository contains the next-generation containerized architecture, validated by CI. An earlier application version has been deployed to an Ubuntu VPS; rollout of the new architecture and production smoke testing are separate, pending deployment steps. The live site may not yet reflect the features described below.

## Overview

TaskTracker combines collaborative task execution with an engineering foundation for understanding how work progresses. It records structured workflow events, maintains participant-level assignment and review histories, and separates operational data, ML-oriented datasets, and product telemetry into distinct data domains.

The project explores a practical question: how can a work management system produce trustworthy, temporally meaningful data for future machine learning and process mining without treating every user interaction as training data?

The current implementation provides the application, event pipelines, dataset governance, and analytics interfaces. Model training, model evaluation, and production inference are future work; the repository does not claim a deployed predictive AI system.

## Product capabilities

| Area | Implemented capabilities |
| --- | --- |
| Work management | Tasks, priorities, deadlines, planning revisions, completion and reopening with reasons, activity history |
| Collaboration | Workspaces, invitations, participant permissions, shared tasks, discussions and attachments |
| Subtask execution | Multiple assignees, assignment periods, participant-level submissions, reviews, revision requests and approvals |
| Work dashboard | Personal work queues, assigned tasks, awaiting-review views and workspace navigation |
| Identity and security | JWT authentication, refresh-token lifecycle, email verification, password recovery, session validation and role-based access |
| Notifications | SignalR updates, persisted inbox, unread counts, pagination and asynchronous invitation email delivery |
| Internationalization | English and Turkish UI, persistent language preferences, localized validation and notification templates |
| Privacy | Consent preferences and history, versioned policy acknowledgments, asynchronous personal data export |
| Administration | Engagement, feature adoption, workflow analytics, funnels, retention, performance, security audit and pipeline health |

## System architecture

The system uses a layered ASP.NET Core application with independently hosted background workers. PostgreSQL is the operational source of truth. Transactional outboxes decouple background delivery from synchronous application operations.

```mermaid
flowchart TB
    U["Browser"]
    C["React / TypeScript"]
    A["ASP.NET Core API<br/>REST + JWT + SignalR"]
    B["Business services<br/>Authorization + validation"]
    D[("Operational PostgreSQL<br/>Tasks, users, consent, outboxes")]
    SC["ClamAV"]
    MW["Messaging Worker"]
    MQ["RabbitMQ<br/>Scoped messaging topology"]
    SMTP["SMTP"]
    ML["ML Analytics Worker"]
    MLD[("ML Analytics PostgreSQL<br/>Projections and datasets")]
    PA["Product Analytics Worker<br/>Publisher + consumer"]
    PAD[("Product Analytics PostgreSQL<br/>EF Core Code First")]
    U --> C --> A --> B --> D
    A --> SC
    D -->|"Business outbox"| MW
    MW <-->|"Publish / consume"| MQ
    MW --> SMTP
    D -->|"ML outbox + consent checks"| ML
    ML --> MLD
    D -->|"Product event outbox"| PA
    PA <-->|"Publish / consume"| MQ
    PA --> PAD
    PAD -->|"Read-only reporting access"| A
```

The Messaging and Product Analytics workers use RabbitMQ; the ML Analytics Worker processes its PostgreSQL outbox directly. These are separate delivery paths, not a single shared training pipeline.

### Data domains

| Domain | Responsibility | Persistence |
| --- | --- | --- |
| Operational | Accounts, tasks, workspaces, assignments, reviews, consent and durable outboxes | PostgreSQL / `TaskTrackerDbContext` / EF Core migrations |
| ML Analytics | Consent-filtered events, process projections, knowledge checkpoints, lineage and dataset artifacts | Separate logical PostgreSQL database managed by the analytics worker |
| Product Analytics | Product events, event receipts, security audit, sessions, daily metrics and retention execution records | Separate PostgreSQL service in production Compose / `ProductAnalyticsDbContext` / independent EF Core migrations |

Production configuration separates database identities and grants, migration credentials, broker access and reporting access. The ML Analytics database is logically separate; this does not imply three independent physical database servers.

## Reliable asynchronous processing

### Business messaging

Invitation delivery is persisted through a business outbox and processed by the Messaging Worker using RabbitMQ and SMTP. Delivery is decoupled from the API request lifecycle, with retries and dead-letter handling rather than assuming an external email service is always available.

SignalR provides real-time UI notifications, while persisted notification state remains available through the API.

### Product event processing

```mermaid
flowchart LR
    E["Browser events / server outcomes"] --> V["Validation + event taxonomy<br/>Consent where required"]
    V --> O[("Product analytics outbox")]
    O --> P["Publisher"]
    P --> Q["RabbitMQ"]
    Q --> W["Consumer"]
    W --> R[("Event receipts + analytics records")]
    W --> DLQ["Dead-letter handling"]
    R --> AD["Admin reporting API"]
    AD --> UI["Admin intelligence dashboard"]
```

The pipeline uses durable messages, bounded batches, retry handling and event identifiers for idempotent ingestion. Duplicate delivery is handled at the persistence boundary; the design does not claim exactly-once distributed delivery.

## ML data engineering and process mining

TaskTracker's ML-oriented pipeline is designed around workflow history rather than arbitrary telemetry.

- Structured task and subtask activity, including assignment periods, submissions, revisions and review outcomes.
- Planning snapshots and temporal event prefixes for reconstructing what was known at a given stage of execution.
- Process projections and knowledge checkpoints for downstream workflow analysis.
- Consent-aware eligibility checks, working-access epochs, participant-level consent and withdrawal processing.
- Dataset schema versioning, export identifiers, content hashes, consent-epoch hashes and lineage tracking.
- Authorized CSV export and worker commands for creation-delay datasets, event prefixes, process projections and temporal features.

```mermaid
flowchart LR
    A["Workflow activity"] --> B[("Operational analytics outbox")]
    B --> C["ML Analytics Worker"]
    C --> D["Consent and access eligibility"]
    D --> E[("ML analytics store")]
    E --> F["Process projections / checkpoints"]
    F --> G["Temporal features / dataset lineage"]
    G -.-> H["Future offline training and evaluation"]
```

The direct dataset API also applies its own authorization and eligibility rules:

- `GET /api/ml-dataset/schema`
- `GET /api/ml-dataset/eligibility`
- `GET /api/ml-dataset/export`

The objective is to enable reproducible, consent-governed datasets for future work on task duration estimation, workflow bottlenecks and process mining. Real-world dataset volume, model quality and predictive performance have not yet been established.

## Product intelligence

Product analytics is separate from ML dataset engineering. It uses a versioned event taxonomy covering product interactions, authoritative task workflow outcomes, system performance and security audit events. The taxonomy defines the allowed vocabulary; instrumentation coverage is not necessarily identical for every event type.

The role-restricted Admin dashboard provides:

| View | Focus |
| --- | --- |
| Summary | Overall product and pipeline indicators |
| Engagement | Active users, sessions and engagement measures |
| Feature adoption | Feature usage and search outcomes |
| Workflows | Task completion, cycle times and revision activity |
| Funnels | Ordered conversion steps within a defined observation window |
| Retention | Cohort-based return activity, including D1/D7/D30 where mature |
| Performance | API latency percentiles, failures and browser navigation measures |
| Security audit | Filterable, paginated security events |
| Pipeline health | Delivery and ingestion health indicators |

Reporting endpoints live under `/api/ProductAnalytics/admin/` and require the Admin role. The reporting path uses read-only analytics database access in production configuration. Session duration and navigation metrics depend on observed events; they are not a complete record of all user activity.

## Security and privacy

Security and data governance are treated as application requirements rather than post-processing steps.

- Versioned password hashing, hashed refresh-token credentials, session validation and revocation.
- Multi-step email verification and password recovery with HMAC-protected verification codes and short-lived reset credentials.
- Server-side authorization for task, workspace, attachment and administrative operations.
- ClamAV attachment scanning, with protected file access and validation.
- FluentValidation request contracts and localized error messages.
- Separate ML and optional product analytics consent, with recorded consent history and withdrawal handling.
- Versioned policy acknowledgments and a Privacy Center.
- Allowlisted product event properties and HMAC-based pseudonyms; raw credentials, emails, task text, search text and file contents are excluded from the product telemetry payload contract.
- Separate security audit processing; product and security telemetry is not used as ML training input.
- Asynchronous, access-controlled personal data export with ZIP archives, expiry and an export manifest.

The current personal data export includes scoped account and application records, attachment metadata rather than binary attachments, and analytics disclosures rather than a raw dump of separate analytics databases. Third-party collaborator information is limited or redacted where appropriate.

These controls are engineering safeguards, not a certification of GDPR, KVKK or other legal compliance. Account erasure and shared-record anonymization policies remain separate product and legal decisions.

## Technology stack

| Layer | Technologies |
| --- | --- |
| Frontend | React 19, TypeScript 6, Vite, React Router, Axios, SignalR client |
| API and business logic | .NET 10, ASP.NET Core, Autofac, FluentValidation, JWT |
| Persistence | PostgreSQL 16, EF Core 10, Npgsql, repositories and Unit of Work |
| Async infrastructure | .NET hosted workers, RabbitMQ 4, transactional outboxes, SMTP |
| Analytics | PostgreSQL event stores, SQL aggregations, projections, lineage and dataset export |
| Infrastructure | Docker Compose, Nginx, Ubuntu, ClamAV, health checks, file-mounted production secrets |
| Verification | xUnit, PostgreSQL and RabbitMQ integration tests, Node test runner, ESLint, GitHub Actions, PowerShell |

## Repository structure

```text
TaskTracker/
├── TaskTracker.API/                  HTTP API, authentication, hubs
├── TaskTracker.Bussiness/            Business services, workflows, validation
├── TaskTracker.Core/                 Operational DbContext, entities, migrations
├── TaskTracker.DataAccess/           EF Core repositories and eligibility queries
├── TaskTracker.Entities/             DTOs and application contracts
├── TaskTracker.Messaging/            Shared messaging infrastructure
├── TaskTracker.Messaging.Worker/     Business outbox and email delivery
├── TaskTracker.Analytics.Worker/     ML events, projections and datasets
├── TaskTracker.ProductAnalytics.Worker/
│   ├── Data/                         Independent analytics persistence
│   └── Migrations/                   Product analytics schema history
├── TaskTracker.Tests/                Backend and integration tests
├── tasktracker-client/               React frontend and frontend tests
├── deploy/                          Configuration, grants and migration checks
├── .github/workflows/validate.yml    Continuous integration
├── compose.yaml                     Local container stack
└── compose.production.yaml          Production topology
```

## Local development

### Docker Compose

Requirements: Docker Engine or Docker Desktop with Linux containers, and Docker Compose v2.

```bash
git clone https://github.com/canengincizmeci/TaskTracker.git
cd TaskTracker
cp .env.example .env
```

Populate the local environment file with appropriate development-only credentials, signing/HMAC keys and SMTP settings. Review the current Compose configuration for Product Analytics settings and use an isolated mail sink or synthetic recipients when testing email.

```bash
docker compose --env-file .env config --quiet
docker compose up -d --build
docker compose ps -a
```

The default application endpoint is **http://localhost:8080**. The local Compose stack includes the API, frontend, PostgreSQL, ClamAV, RabbitMQ, Messaging Worker and Product Analytics services. The ML Analytics Worker has separate source/target configuration and is included in the production workers profile.

Stop the local stack without deleting persistent volumes:

```bash
docker compose down
```

### Native development

Requirements: .NET 10 SDK, Node.js 24, npm, PostgreSQL and the applicable external services.

```bash
dotnet restore TaskTracker.slnx

dotnet ef database update \
  --project TaskTracker.Core \
  --startup-project TaskTracker.API \
  --context TaskTrackerDbContext

dotnet run --project TaskTracker.API
```

Configure local connection strings, signing keys and other runtime settings through user secrets or environment variables before starting the API. For the independent Product Analytics database, configure its own connection string and apply its migration runner separately.

In another terminal:

```bash
cd tasktracker-client
npm ci
npm run dev
```

For invitation email testing on Windows, the repository includes [isolated messaging development](deploy/Start-MessagingDev.ps1) and [native local messaging](deploy/Start-LocalMessaging.ps1) scripts. Review their configuration before running them.

## Testing and continuous integration

The [Validate workflow](.github/workflows/validate.yml) runs on pushes and pull requests with three independent jobs.

| Job | Coverage |
| --- | --- |
| Backend | Restore and vulnerability policy, unit and integration tests with disposable PostgreSQL/RabbitMQ, operational EF Core model drift |
| Frontend | npm audit, localization consistency, lint, automated frontend tests and production build |
| Container build | Compose checks, positive/negative production configuration tests, image builds and actual migration execution |

**Verified baseline:** [CI run #48003266922](https://github.com/canengincizmeci/TaskTracker/actions/runs/48003266922), commit `f08425b`, December 8, 2026.

- 713 backend tests passed, zero failures and zero skipped.
- Frontend validation passed.
- Nine production images built successfully.
- All production configuration positive and negative checks passed.
- 49 operational migrations and one independent Product Analytics migration applied successfully and passed idempotency checks.
- All three CI jobs succeeded.

These are results for the cited revision, not claims about every future commit or production uptime.

Run selected checks locally:

```bash
dotnet test TaskTracker.slnx -c Release
```

Database and broker integration tests require isolated test services and the environment variables defined in the workflow. A run without those services may skip integration coverage.

```bash
cd tasktracker-client
npm ci
npm run i18n:check
npm run lint
node --test --test-timeout=15000 --test-concurrency=1 tests/*.test.mjs
npm run build
```

## Production architecture and release process

The intended next deployment uses an HTTPS edge proxy on Ubuntu, a loopback-bound containerized frontend, private database and broker networks, persistent volumes, and separate worker services.

```mermaid
flowchart TB
    I["Internet / HTTPS"] --> N["Host edge proxy"]
    N --> C["Loopback-bound client / Nginx"]
    C --> A["API"]
    A --> DB[("Operational database service")]
    A --> CL["ClamAV"]
    DB --> ML["ML Analytics Worker"]
    DB --> M["Messaging Worker"]
    DB --> P["Product Analytics Worker"]
    M <--> R["RabbitMQ"]
    P <--> R
    P --> PDB[("Product Analytics database service")]
    M --> SMTP["SMTP"]
```

The production Compose file uses explicit migration and worker profiles. Schema changes are executed as a controlled deployment step, not assumed to happen automatically at API startup.

Relevant configuration and verification entry points:

- [Production Compose](compose.production.yaml)
- [Production environment template](.env.production.example)
- [Production configuration validator](deploy/Validate-ProductionConfig.ps1)
- [Production configuration tests](deploy/Test-ProductionConfigValidation.ps1)
- [Migration smoke tests](deploy/Test-CiMigrations.ps1)
- [Operational worker grants](deploy/production-worker-grants.sql)
- [ML analytics target grants](deploy/analytics-worker-target-grants.sql)
- [Product Analytics grants](deploy/product-analytics-grants.sql)

Before rollout, provision real secrets outside the repository, configure TLS and SMTP, prepare the databases and scoped roles, verify broker definitions, back up existing data, apply migrations and grants, and confirm service readiness and end-to-end smoke tests. Define retention settings and a rollback procedure before collecting real production data.

The production template is a configuration example, not a ready-to-deploy secret file. CI success is not a substitute for these production checks.

## Roadmap

- [x] Collaborative work management and participant-level subtask execution
- [x] Asynchronous messaging and real-time notifications
- [x] Consent-aware ML dataset engineering and lineage
- [x] Independent Product Analytics pipeline and Admin dashboard
- [x] Privacy Center, data export and bilingual interface
- [x] Automated container and migration validation
- [ ] Deploy the new containerized release and verify production behavior
- [ ] Collect and assess eligible real-world workflow data
- [ ] Build reproducible ML baselines and evaluate predictive performance
- [ ] Explore predictive process monitoring and AI-assisted work management after data validation

## Author

**Can Engin Çizmeci**  
Computer Engineering Student · Backend, Data & AI Engineering

[GitHub profile](https://github.com/canengincizmeci)
