# CadenceE (CRM)

CadenceE is a CRM for private members' clubs, hospitality venues and sales teams. It handles:
- leads, followed through five phases to the deposit;
- contracts signed online;
- members, households, renewals and events;
- tabs, dues and statements, with Swiss QR-bill and TWINT;
- email, reports and an AI assistant.

It also runs the public website, www.cadencee.ai.

| | |
|---|---|
| **Owner** | kiarashjam |
| **Status** | In production at www.cadencee.ai, in daily use at Pavillon 46. Actively developed. |
| **Stack** | React 18, Vite and TypeScript (`src/`); ASP.NET Core 8 with EF Core 8 on SQL Server (`backend/`) |
| **Hosting** | Azure, West Europe: Static Web Apps (frontend), App Service (API), Azure SQL |
| **Issues** | GitHub Issues on this repository |

The code is original, not a fork of another CRM. Third-party libraries are listed in [ATTRIBUTIONS.md](./ATTRIBUTIONS.md).

## Prerequisites

- Node.js 22.12 or later, and npm
- .NET 8 SDK
- Docker, for a local SQL Server and the backend API tests

## Set up and run

```bash
npm ci                     # frontend dependencies
docker compose up -d       # local SQL Server (development only)
cd backend && dotnet run --project src/ACI.WebApi   # API, prints its port (e.g. 5160)
```

In another terminal, from the repository root:

```bash
echo "VITE_API_URL=http://localhost:5160" > .env   # .env is git-ignored; never commit it
npm run dev
```

Without `VITE_API_URL`, the app runs on mock data. You can also try it with no backend at all: **Explore the demo** on the sign-in page, or `/login?demo=1`.

For more detail, see [LOCAL_DEV.md](./LOCAL_DEV.md) and [RUN_FROM_SCRATCH.md](./RUN_FROM_SCRATCH.md).

## Test and lint

| What | Command |
|---|---|
| Type-check, tests included | `npx tsc --noEmit` |
| Lint | `npm run lint` |
| Frontend tests | `npx vitest run` |
| Build (Vite and the prerender) | `npm run build` |
| Backend unit tests | `dotnet test backend/tests/ACI.Application.Tests` |
| Backend API tests (SQL Server via Docker) | `backend/tests/run-shard.sh <n> 4` |

CI runs all of these on every pull request (`.github/workflows/ci.yml`). It also runs:
- a gitleaks secret scan of the new commits;
- CodeQL static analysis (`.github/workflows/codeql.yml`).

Dependabot proposes dependency updates every week.

To catch a secret before it is even committed, install the pre-commit hook once:

```bash
pip install pre-commit && pre-commit install   # runs gitleaks on every commit (.pre-commit-config.yaml)
```

## How changes are made

- Work on a short-lived branch and open a pull request. Nobody pushes to `main`.
- Another person reviews every pull request: two reviewers for authentication, permissions, payments, secrets or infrastructure. AI-written changes are never auto-merged.
- Merging to `main` runs the checks, waits for approval of the production deploy, and then deploys. See [DEPLOY.md](./DEPLOY.md).
- Secrets never go in code, Git, tickets, chat or AI tools. They live in GitHub Actions secrets and Azure app settings; [DEPLOY.md](./DEPLOY.md) lists them by name.
- AI tools working in this repository follow [CLAUDE.md](./CLAUDE.md).

## More documentation

- [DEPLOY.md](./DEPLOY.md): environments, pipeline, approvals, secrets by name, rollback.
- [docs/MONITORING.md](./docs/MONITORING.md): health checks, alerts, the System health page.
- [docs/SEO.md](./docs/SEO.md): the public site, its pages and guides.
- [docs/INTEGRATION_API.md](./docs/INTEGRATION_API.md): the integration API.
- [PROJECT_STRUCTURE_REPORT.md](./PROJECT_STRUCTURE_REPORT.md): a tour of the repository.
- [SECRETS_SETUP.md](./SECRETS_SETUP.md): setting up the secrets the pipeline needs.
