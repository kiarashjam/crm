# CLAUDE.md: how to work in this repository

Read by Claude Code at the start of every session. Short and factual. It must never hold
secrets, production hostnames or customer data. Update it in the same pull request as
anything it describes.

## What this is

CadenceE (www.cadencee.ai) is a CRM for private clubs, hospitality venues and sales teams.

- **Frontend:** React 18, Vite and TypeScript, in `src/`.
- **Backend:** ASP.NET Core 8 with EF Core 8 on SQL Server, in `backend/`.
- **Hosting:** Azure. The frontend is on Static Web Apps, the API on App Service, and the data in Azure SQL (West Europe).
- **Owner:** kiarashjam.
- **Deploying:** see `DEPLOY.md`.

## Commands

| What | Command |
|---|---|
| Install | `npm ci` |
| Frontend dev server (mock data unless `VITE_API_URL` is set) | `npm run dev` |
| Type-check, tests included (what CI runs; `npm run typecheck` skips tests) | `npx tsc --noEmit` |
| Lint | `npm run lint` |
| Frontend tests | `npx vitest run [path]` |
| Build (Vite, then the prerender of the public site) | `npm run build` |
| Backend build | `dotnet build backend/ACI.sln` |
| Backend unit tests | `dotnet test backend/tests/ACI.Application.Tests` |
| Backend API tests (need SQL Server: `docker compose up -d`, `CADENCE_TEST_SQLSERVER`) | `backend/tests/run-shard.sh <n> 4` |
| New database migration (from `backend/`) | `dotnet ef migrations add <Name> -p src/ACI.Infrastructure -s src/ACI.Infrastructure -o Migrations` |

## Layout

- `src/app/`: pages, components, API clients (`api/`), React Query hooks (`hooks/queries/`), `i18n/` (English, French, German) and the public site (`marketing/`).
- `backend/src/`: `ACI.Domain`, `ACI.Application` (services, emails, texts), `ACI.Infrastructure` (EF Core, migrations, background services), `ACI.WebApi` (controllers, monitoring).
- `backend/tests/`: xUnit tests. `docs/`: monitoring, SEO, integrations. `.github/workflows/`: CI, CodeQL and deploy.

## Conventions

- Every user-facing text exists in English, French and German. Swiss German uses no ß.
- Schema changes go only through EF migrations, never through start-up DDL. The backend tests fail if the model has a change no migration makes.
- Public site pages come from `src/app/marketing/routes.ts` (see `docs/SEO.md`). Claims on the site must be true of the product today.
- Tests go with every change. Keep pull requests small enough to review in under an hour.

## No-go areas

- Never read, print or edit any of these:
  - `.env` files and `appsettings.*.local.json`;
  - publish profiles, `*.pfx`, `*.pem` and `*.key` files;
  - Terraform or Bicep state;
  - production configuration.

  `.claude/settings.json` denies these.
- Never ask for, paste or log secrets, connection strings, or customer or personal data. Never copy production data into development.
- Never push to `main`, force-push, merge a pull request, or change GitHub or Azure settings. Production changes only through the deploy pipeline.
- Never commit build output (`dist/`, `node_modules/`) or agent worktrees (`.claude/worktrees/`).

## Before a pull request

1. `npx tsc --noEmit`, `npm run lint`, and the vitest and dotnet tests for what changed. Add `npm run build` when the public site changed.
2. Update `README.md`, `DEPLOY.md` and this file if what they describe changed.
3. A person other than the author reviews and merges every pull request. Changes to authentication, permissions, payments, secrets or infrastructure need two reviewers. AI-written changes are never auto-merged: the person who opens the pull request must understand and test them.

## Summary at the end of every answer
At the end of every response, after the full answer, add a section titled "Summary" with 2–3 short, plain sentences: what was done or what the answer is, and anything I need to do next. No bullet points, code, file paths or symbols in it, so it sounds natural when read aloud.

## Writing emails for me

Every email you write, reply to or draft for me (Outlook, Gmail, or text for me to paste) must be very, very short and in very easy English, so people read all of it. Long emails are hard for me and for the people I send them to.

- To a colleague (Loïc, Harry, Hugo, Roberto and so on): 1–3 short sentences, under about 40 words.
- To anyone else: 2–4 short sentences, under about 60 words. Go longer only if I ask.
- Short but always respectful: ask with "Could you please…", say thank you once, and never sound like an order, a threat or blame ("I need your answer, or…").
- One topic and one ask per email. If there is more to say, put it in an attached file or suggest a call, and tell me what you left out.
- Put the point or the ask in the first sentence. No warm-up lines ("I hope this email finds you well", "I wanted to reach out").
- Short paragraphs of 1–2 sentences. Use bullets only for 3 or more items, dates or numbers.
- Very easy, everyday words and short sentences. Cut background, filler, repeated points, extra thank-yous and closing summaries.
- End with the next step or one clear question, then a one-line sign-off.
- Subject line: under 8 words, saying what the email is about.
- If a fact is missing (a date, a name, a number), put it in [brackets] and ask me. Don't write around it.
- Never put the language-learning lists inside the email. They go after it, in your reply to me.
