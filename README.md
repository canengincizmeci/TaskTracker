# TaskTracker

**A full-stack work management and collaboration platform with consent-aware data engineering, product analytics, and asynchronous event processing.**

[![Validate](https://github.com/canengincizmeci/TaskTracker/actions/workflows/validate.yml/badge.svg?branch=master)](https://github.com/canengincizmeci/TaskTracker/actions/workflows/validate.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![React 19](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=111)](https://react.dev/)
[![TypeScript](https://img.shields.io/badge/TypeScript-6-3178C6?logo=typescript&logoColor=white)](https://www.typescriptlang.org/)
[![PostgreSQL](https://img.shields.io/badge/PostgreSQL-16-4169E1?logo=postgresql&logoColor=white)](https://www.postgresql.org/)
[![RabbitMQ](https://img.shields.io/badge/RabbitMQ-4-FF6600?logo=rabbitmq&logoColor=white)](https://www.rabbitmq.com/)
[![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](https://www.docker.com/)
[![Python](https://img.shields.io/badge/Python-3.14-3776AB?logo=python&logoColor=white)](https://www.python.org/)
[![FastAPI](https://img.shields.io/badge/FastAPI-0.170-009688?logo=fastapi&logoColor=white)](https://fastapi.tiangolo.com/)

**Live application:** [canncodehub.com](https://canncodehub.com)

> **Release & ML status:** The containerized application and experimental ML inference stack are deployed to the production VPS. The ML models are trained and evaluated solely on synthetic data (`experimental: true`, `real_world_validated: false`); real-world validation on production user data has not yet been performed.

## Overview

TaskTracker combines collaborative task execution with an engineering foundation for understanding how work progresses. It records structured workflow events, maintains participant-level assignment and review histories, and separates operational data, ML-oriented datasets, and product telemetry into distinct data domains.

The project explores a practical question: how can a work management system produce trustworthy, temporally meaningful data for machine learning and process mining without treating every user interaction as training data?

TaskTracker provides the core application, consent-governed event and dataset pipelines, product analytics, and an experimental Predictive Process Monitoring module (`TaskTracker.MachineLearning`) integrated across Python FastAPI, ASP.NET Core, React, and Docker. Real-world model validation remains future work.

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
| Experimental ML predictions | Creation-time delay risk and checkpoint-based remaining-time estimates, independent opt-in inference consent, synthetic provenance disclosure |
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
    MLS["ML Inference Service<br/>FastAPI + scikit-learn"]
    MW["Messaging Worker"]
    MQ["RabbitMQ<br/>Scoped messaging topology"]
    SMTP["SMTP"]
    ML["ML Analytics Worker"]
    MLD[("ML Analytics PostgreSQL<br/>Projections and datasets")]
    PA["Product Analytics Worker<br/>Publisher + consumer"]
    PAD[("Product Analytics PostgreSQL<br/>EF Core Code First")]
    U --> C --> A --> B --> D
    A --> SC
    A -.->|"Internal network (optional)"| MLS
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

The objective is to enable reproducible, consent-governed datasets for task duration estimation, workflow bottlenecks and process mining.

### Predictive Process Monitoring (Experimental ML)

TaskTracker includes an experimental Predictive Process Monitoring module ([TaskTracker.MachineLearning](TaskTracker.MachineLearning/README.md)) integrated end-to-end across Python FastAPI, ASP.NET Core, React, and Docker:

- **Synthetic dataset, validation, and leakage prevention**: Trained and evaluated on `6,000` synthetic tasks and `26,322` workflow events verified by `25` automated integrity checks and EDA. Uses chronological 70% / 15% / 15% cutoffs with temporal purging (`completed_at_utc >= cutoff` excluded from train/validation), immutable `TaskPlanningSnapshot` creation features, and `TaskActivity` event reconstruction strictly up to the selected checkpoint (`<= prediction_at_utc`).
- **Model A — Delay Risk Classification (`Random Forest`, `max_depth=10`)**: Predicts whether a task will exceed its original due date from 9 creation-time features (`test ROC-AUC: 0.7931`, `test accuracy: 0.7300` on 900 synthetic test tasks).
- **Model B — Remaining Time Regression (`SVR`, `C=10.0`)**: Predicts remaining completion hours from 9 creation-time features plus 7 dynamic workflow features evaluated at fixed elapsed-time checkpoints `0, 24, 48, 72, 168, 336` hours (`test MAE: 61.5738 hours`, `R²: 0.2592` on 3,294 synthetic test snapshots). Requests outside supported checkpoints are rejected, and past-checkpoint estimates are explicitly labeled with their checkpoint time and age.
- **Robustness evaluation**: `12` independent frozen-model synthetic experiments across `4` workload regimes (`mixed`, `normal`, `busy`, `variable`; 3 runs × 1,000 tasks each) without refitting.
- **FastAPI, ASP.NET Core, and React integration**:
  - Python FastAPI (`GET /health`, `POST /predict`) verifies SHA-256 checksums, manifests, and pinned library versions at startup.
  - ASP.NET Core (`MlPredictionController`, `MlPredictionHttpClient`, `TaskMlFeatureExtractor`) exposes `GET /api/ml-predictions/consent`, `PUT /api/ml-predictions/consent`, and `GET /api/ml-predictions/tasks/{taskId}?checkpointHours=...` across all authorized task types (personal, assigned, shared, collaborative, and workspace tasks).
  - Inference consent is governed separately from dataset-training consent (`UserMlInferenceConsentEvents`). No user IDs, task titles, descriptions, or tokens are sent to the Python service. If the ML container is stopped or unreachable, prediction endpoints fail gracefully (`503`) while normal task operations continue unaffected.
  - React (`TaskMlPredictionPanel` and `PrivacySettingsPage`) renders predictions, checkpoint selection, explicit synthetic provenance notices, and opt-in/withdrawal controls.
- **Real-world limitation**: All reported metrics come from synthetic data; real-world predictive performance on production user behavior has not yet been validated.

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
| Machine learning | Python 3.14, FastAPI, Uvicorn, scikit-learn, pandas, NumPy, Joblib |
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
├── TaskTracker.MachineLearning/      Synthetic PPM experiments and FastAPI inference service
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

To include the optional Python ML inference container (`ml` profile) alongside the local stack:

```bash
docker compose --env-file .env --profile ml up -d --build
```

For standalone Python environment setup and experiment reproduction, see [TaskTracker.MachineLearning/README.md](TaskTracker.MachineLearning/README.md).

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
| Container build | Compose checks (including `--profile ml`), positive/negative production configuration tests, image builds (excluding model artifacts) and actual migration execution |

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
    A -.-> MLS["ML Inference Service (internal network)"]
    DB --> ML["ML Analytics Worker"]
    DB --> M["Messaging Worker"]
    DB --> P["Product Analytics Worker"]
    M <--> R["RabbitMQ"]
    P <--> R
    P --> PDB[("Product Analytics database service")]
    M --> SMTP["SMTP"]
```

The production Compose file uses explicit `migration`, `workers`, and `ml` profiles. Schema changes are executed as a controlled deployment step, not assumed to happen automatically at API startup. The `ml` service runs as non-root UID/GID `1654` with a read-only root filesystem, a read-only model artifact bind mount, a `768m` memory limit, no exposed host ports, and an internal `ml_inference` network shared only with `api`.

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

## Author

**Can Engin Çizmeci**  
Computer Engineering Student · Backend, Data & AI Engineering

[GitHub profile](https://github.com/canengincizmeci)
