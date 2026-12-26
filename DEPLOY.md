# Publish to GitHub and Azure

## At a glance

### Environments

| Environment | Where | Deployed from | Who can deploy |
|---|---|---|---|
| **Production** | Azure, West Europe: Static Web App (www.cadencee.ai), App Service (the API), Azure SQL | `main`, by the pipeline only | The pipeline, after the GitHub environment `production` approves |
| **Local development** | Your machine: `docker compose up -d` (SQL Server), `dotnet run`, `npm run dev` | Any branch | Anyone |

There is no staging environment yet. Every pull request is checked in CI against a throwaway SQL Server instead. Production data never leaves production: development uses the local database or the in-browser demo.

### Pipeline

`.github/workflows/deploy.yml` runs on a push to `main`, on a published release, on **Run workflow**, and on 31 December for the end of the launch offer. Each step runs only if the one before it passed:

1. **checks** (`ci.yml`): backend build and tests in four shares; frontend type-check, lint, tests and build; gitleaks secret scan of the new commits.
2. **approve**: waits for the `production` environment's required reviewers, if any are set (see below).
3. **backend** (`deploy-backend.yml`):
   - publishes the API;
   - sets its app settings from the secrets below;
   - polls `/health` and `/db-status` until they answer, and fails the deploy if they don't.
4. **build_and_deploy**: builds and prerenders the frontend, deploys it to Static Web Apps, then tells IndexNow which pages are new.

One deploy runs at a time. A newer push waits for the deploy already running. No one deploys by hand, and no setting is changed in the Azure portal. Changes go through a pull request.

### Approvals: setting them up (repository owner)

GitHub → **Settings** → **Environments** → **production**:
- **Required reviewers**: the people who may approve a production deploy.
  - With two or more people, also tick **Prevent self-review**.
  - With no reviewer set, the **approve** step passes by itself.
- **Deployment branches and tags**: `main` only.

The scheduled 31 December rebuild also waits for this approval.

Branch protection for `main` is set by the owner too:
- GitHub → **Settings** → **Rules** → **Rulesets**: require a pull request with one approving review from someone other than the author.
- Require the CI checks and CodeQL to pass.
- Block force pushes and deletion.

### Secrets and variables, by name only

The values live in GitHub → **Settings** → **Secrets and variables** → **Actions**, and in the Azure Web App's app settings. They never go in this repository, tickets, chat or AI tools.

| Name | Kind | Used for |
|---|---|---|
| `AZURE_STATIC_WEB_APPS_API_TOKEN` | Secret | Deploying the frontend |
| `AZURE_WEBAPP_NAME` | Secret | The API's Web App name |
| `AZURE_WEBAPP_PUBLISH_PROFILE` | Secret | Deploying the API package |
| `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_CLIENT_SECRET` | Secrets | The pipeline's Azure sign-in, used to set app settings |
| `SENDGRID_API_KEY` | Secret | Outgoing email |
| `PLATFORM_ADMIN_EMAILS` | Secret | Who may open Site analytics, and open a workspace to Claude |
| `MONITORING_TEAMS_WEBHOOK_URL` | Secret | Monitoring alerts (`monitoring-setup.yml`) |
| `ADMIN_REPORT_PASSPHRASE` | Secret | The admin report workflows |
| `VITE_API_URL`, `API_BASE_URL`, `SPA_BASE_URL` | Variables | The addresses of the API and the app |
| `VITE_CONTACT_EMAIL`, `VITE_GOOGLE_SITE_VERIFICATION`, `VITE_BING_SITE_VERIFICATION` | Variables | Public-site contact address and search-console verification |
| `MONITORING_RESOURCE_GROUP`, `PAVILLON_WEBAPP_NAME` | Variables | Monitoring setup |
| `ASSISTANT_HUB_URL`, `ASSISTANT_CHANGES` | App settings, set by hand | Letting the team use CadenceE from Claude; closed until the first is set (SECRETS_SETUP.md, section 5d) |

**Rotation:**
- Rotate a secret every 90 days.
- Rotate at once when someone with access leaves, a laptop is lost, or a secret may have been exposed.
- Report a possible leak to security within 15 minutes, then revoke and rotate it.

Two changes are recommended, both for the owner:
- Replace `AZURE_CLIENT_SECRET` and the publish profile with OpenID Connect (a federated credential on the app registration), so the pipeline holds no long-lived Azure credential.
- Move the app's own secrets into Azure Key Vault, referenced from the app settings.

### Rollback

1. **A bad release (code):**
   - On GitHub, open the pull request that caused it and click **Revert**, then merge the revert pull request.
   - The pipeline checks it, waits for approval, and deploys the previous code, frontend and API together.
   - This is the normal way back: it keeps `main` true to what runs.
2. **A bad release that must go now:** approve the revert's deploy as soon as its checks pass. Don't skip the checks.
3. **A database migration:**
   - Migrations only ever move forward: the API applies them at start-up.
   - To undo one, write a new migration that reverses it, then ship it like any change.
   - Reverting the code alone leaves the schema as it is. A new column the old code doesn't know is harmless; a dropped or renamed one is not, which is why such changes need two reviewers.
4. **Lost or damaged data:** restore Azure SQL to a point in time.
   - Azure portal → SQL database → **Restore** → a time before the damage, **into a new database**. Never overwrite the live one.
   - Check the copy.
   - Then point the app's connection string at it through the pipeline, or copy back only the rows that are needed.
   - Write down what happened (see Incidents).

### Post-deploy checks

- The backend job already fails unless `/health` answers 200 and `/db-status` answers `ok` after the restart.
- After a deploy, open www.cadencee.ai, sign in, and open a lead.
- **Settings › System health** shows the live status of the API and the member portal.

### Incidents

If a secret leaks, or may have leaked:
1. Report it within 15 minutes, saying what leaked, where and when.
2. Disable it (keep it for evidence; don't delete it) and revoke sessions.
3. Rotate it and every secret that identity could read.
4. Check the Azure activity log since the earliest possible exposure.
5. Remove it from Git history.
6. Write a short note within 5 working days.

For a personal-data breach, the owner decides on notifying the FDPIC (Switzerland), and the ICO (UK) within 72 hours where it applies.

---

## 1. Publish to GitHub

Create a new repository on GitHub (e.g. `crm` or `aci`), then run:

```powershell
cd "c:\Users\KiaJamishidi\OneDrive - BonApp Group\Documents\repo\crm"

git init
git add .
git commit -m "Initial commit"
git branch -M main
git remote add origin https://github.com/YOUR_USERNAME/YOUR_REPO_NAME.git
git push -u origin main
```

Replace `YOUR_USERNAME` and `YOUR_REPO_NAME` with your GitHub username and repo name.

## 2. Create Azure resources (resource group, Static Web App, SQL, Backend Web App)

All resources are created in the **same resource group**.

### Option A: West Europe (recommended – cheapest, West Europe location)

```powershell
# Creates rg-crm-aci-we with Free/Basic tiers in West Europe
./scripts/azure-create-west-europe.ps1 -SqlAdminPassword 'YourSecurePwd1!' -CreateServicePrincipal
```

`-CreateServicePrincipal` creates Azure credentials for GitHub Actions automatically.

### Option B: East US 2 (legacy)

- Install [Azure CLI](https://learn.microsoft.com/en-us/cli/azure/install-azure-cli) if needed.
- Log in: `az login`
- Run the script **(SQL admin password required)**:

```powershell
./scripts/azure-create.ps1 -SqlAdminPassword 'YourSecurePwd1!'
```

The password must have at least 8 characters, upper, lower, number, and a special character. Avoid `"` and `'` in the password.

**Optional parameters:**

```powershell
./scripts/azure-create.ps1 `
  -ResourceGroupName "rg-crm-aci" `
  -StaticWebAppName "aci" `
  -Location "eastus2" `
  -SqlAdminPassword 'YourSecurePwd1!' `
  -SqlServerName "aci-sql-mysuffix" `
  -SqlDatabaseName "ACI" `
  -SqlAdminLogin "sqladmin" `
  -AppServicePlanName "asp-aci" `
  -WebAppName "aci-api-mysuffix"
```

**Frontend-only (no database or backend):**

```powershell
./scripts/azure-create.ps1 -SkipBackendAndDatabase
```

(This only creates the resource group and Static Web App, like the original script. No `-SqlAdminPassword` needed.)

**Finish Web App only** (if the main script timed out after creating SQL):

```powershell
./scripts/azure-create-webapp-only.ps1 -SqlAdminPassword 'YourPwd1!' -SqlServerName "aci-sql-XXXXXX" -WebAppName "aci-api-XXXXXX"
```

Use the same suffix as your SQL server (see Azure Portal → SQL servers).

The script prints:

- **Static Web App** deployment token and URL
- **Backend Web App** name and URL
- **GitHub secrets** to add (see below)

## 3. Add GitHub secrets (and optional variable)

1. Open your repo on GitHub → **Settings** → **Secrets and variables** → **Actions**.
2. Add **Secrets**:

| Secret | Value |
|--------|--------|
| `AZURE_STATIC_WEB_APPS_API_TOKEN` | Token printed by the script (for frontend deploy) |
| `AZURE_WEBAPP_NAME` | Backend Web App name (e.g. `aci-api-xxxxx`) printed by the script |
| `AZURE_WEBAPP_PUBLISH_PROFILE` | Download from Azure Portal → **Web App** (your backend app) → **Get publish profile** → paste entire XML |
| `AZURE_CLIENT_ID` | Application (client) ID of the app registration (for backend deploy) |
| `AZURE_TENANT_ID` | Directory (tenant) ID of the app registration |
| `AZURE_SUBSCRIPTION_ID` | Your Azure subscription ID |
| `AZURE_CLIENT_SECRET` | Client secret value from the app registration (Certificates & secrets) |

**Creating the four Azure login secrets (for backend deploy):**

1. In Azure Portal: **Microsoft Entra ID** → **App registrations** → **New registration** (e.g. name `github-actions-crm`). Note the **Application (client) ID** and **Directory (tenant) ID**.
2. In the app: **Certificates & secrets** → **New client secret** → copy the **Value** (not the Secret ID).
3. **Subscriptions** → your subscription → **Access control (IAM)** → **Add role assignment** → Role: **Contributor** → Members: select the app you created → Save. Note your **Subscription ID** (Subscriptions → your subscription).
4. Add these four **repository secrets** in GitHub (Settings → Secrets and variables → Actions):
   - `AZURE_CLIENT_ID` = Application (client) ID  
   - `AZURE_TENANT_ID` = Directory (tenant) ID  
   - `AZURE_SUBSCRIPTION_ID` = Subscription ID  
   - `AZURE_CLIENT_SECRET` = client secret value

3. **Optional** – so the frontend calls the deployed API:
   - **Variables** → **New repository variable**
   - Name: `VITE_API_URL`
   - Value: backend URL (e.g. `https://aci-api-xxxxx.azurewebsites.net`), no trailing slash

## 4. Deploy

**Checks (CI)**  
- Workflow: `CI` (`.github/workflows/ci.yml`)  
- Runs on every **pull request** and every push to a branch other than `main`: backend build and `dotnet test` (with a SQL Server container), frontend `tsc --noEmit`, lint, Vitest and build.

**Deploy (backend, then frontend)**  
- Workflow: `Build and deploy to Azure Static Web Apps` (`.github/workflows/deploy.yml`)  
- Runs on **push to `main`**, on **publish release**, or via **Run workflow**.  
- Runs the CI checks first. Only if they pass does it deploy the backend (`deploy-backend.yml`, which has no trigger of its own), and only once the backend is deployed does it deploy the frontend. One deploy runs at a time.

## 5. Verify

1. **Frontend:** Open the Static Web App URL from the script (e.g. `https://aci.azurestaticapps.net`). Confirm the app loads and SPA routing works.
2. **Backend:** Open `https://<your-webapp-name>.azurewebsites.net` (or `/swagger` if you enable it in production). Confirm the API responds (e.g. 401 on protected routes without a token).
3. If `VITE_API_URL` is set, use the frontend, log in, and check that API calls go to the deployed backend.

## 6. Update Azure database and publish website

### How the Azure database is updated

The schema comes from the **EF Core migrations** in `backend/src/ACI.Infrastructure/Migrations`, applied by the backend **on startup** (`Program.cs` → `MigrateAsync()`). No separate “run migration” step is needed as long as the Web App has the correct connection string (the create script sets `ConnectionStrings__DefaultConnection`). Two instances starting together take turns (a SQL Server application lock), so a scale-out or slot swap does not run a migration twice.

- **A new, empty database** is made by the migrations, starting with the **baseline** migration, which creates the whole schema.
- **A database made before the baseline** (production, and any copy of it) already has those tables. On the first start of the release that brought the baseline, the old start-up DDL brings it fully up to date, then the baseline is **recorded** in `__EFMigrationsHistory` without being run. In the log: `Recorded the baseline migration ... without running it`. A plain index the baseline has and the database lacks is made just before. Anything that still differs from the model (a missing unique index or foreign key, a type) is logged once as a warning, `The database differs from the baseline: ...`; read those before writing a migration that touches the same objects. If the database still lacks a table or column the model maps, the baseline is **not** recorded: `/db-status` reports the error and the log lists what is missing.
- **Changing the schema** is a new migration, never new start-up DDL. From `backend/`: `dotnet ef migrations add <Name> -p src/ACI.Infrastructure -s src/ACI.Infrastructure -o Migrations` (needs the `dotnet-ef` tool, version 8). The backend tests fail when the model has a change no migration makes.

### Publish the website (frontend + backend)

1. **Push to `main`**
   - Every push to `main` runs the checks, then deploys the backend, then the frontend. If a check fails, nothing is deployed.

2. **To update the Azure database** (apply the latest migration):
   - Deploy the backend: either **push to `main`** or **run the deploy manually**:
     - GitHub → **Actions** → **Build and deploy to Azure Static Web Apps** → **Run workflow** → Run.
   - After the backend finishes deploying, the Web App restarts and runs `MigrateAsync()`, updating the Azure SQL database.

3. **Ensure frontend talks to the backend**
   - In GitHub: **Settings** → **Secrets and variables** → **Actions** → **Variables** → set `VITE_API_URL` to your backend URL (e.g. `https://aci-api-xxxxx.azurewebsites.net`, no trailing slash). Re-run the frontend workflow or push a small change to trigger a new frontend build so the new variable is baked in.

### Checklist: confirm everything is working

| Check | How |
|-------|-----|
| Backend is live | Open `https://<AZURE_WEBAPP_NAME>.azurewebsites.net` (or `/swagger`). You should get 200 or 401, not 500. |
| Database is updated | After a backend deploy, `GET /db-status` answers `"status":"ok"`, and `SELECT MigrationId FROM __EFMigrationsHistory` lists the baseline and every migration after it. |
| Frontend is live | Open your Static Web App URL (e.g. `https://<name>.azurestaticapps.net`). The app should load. |
| Frontend → backend | Log in from the Static Web App. If `VITE_API_URL` is set correctly, login and data (leads, deals, etc.) use the Azure backend. |
| CORS | If the frontend shows CORS errors when calling the API, ensure the Web App has `Cors__AllowedOrigins` including your Static Web App host (the create script sets this). |

### If the backend workflow didn’t run

- The backend is deployed by **Build and deploy to Azure Static Web Apps**, after its checks pass. If a check failed, fix it and push again; to redeploy without a change, **Actions** → **Build and deploy to Azure Static Web Apps** → **Run workflow**.

### Optional: run migrations against Azure from your machine

If you need to apply migrations to Azure SQL without redeploying (e.g. you have the connection string and want to update the DB from local). Only on a database whose `__EFMigrationsHistory` already holds the baseline: on one made before it, start the backend once first, which records the baseline after bringing the database up to date. Run on such a database, `database update` would try to create every table again and stop at the first.

1. Get the connection string from **Azure Portal** → your Web App → **Configuration** → **Application settings** → `ConnectionStrings__DefaultConnection` (or Connection strings).
2. From the repo root:

```powershell
cd backend
$env:ConnectionStrings__DefaultConnection = "Server=tcp:YOUR_SQL_SERVER.database.windows.net,1433;Initial Catalog=ACI;..."
dotnet ef database update --project src/ACI.Infrastructure/ACI.Infrastructure.csproj --startup-project src/ACI.WebApi/ACI.WebApi.csproj
```

Normally you don’t need this: deploying the backend and letting it run `MigrateAsync()` on startup is enough.

## Summary

| Step | What |
|------|------|
| 1 | Push code to GitHub |
| 2 | Run `./scripts/azure-create-west-europe.ps1 -SqlAdminPassword '...' -CreateServicePrincipal` (West Europe) or `./scripts/azure-create.ps1 -SqlAdminPassword '...'` (East US 2) |
| 3 | Add `AZURE_STATIC_WEB_APPS_API_TOKEN`, `AZURE_WEBAPP_NAME`, `AZURE_WEBAPP_PUBLISH_PROFILE`, and `AZURE_CLIENT_ID` / `AZURE_TENANT_ID` / `AZURE_SUBSCRIPTION_ID` / `AZURE_CLIENT_SECRET`; set `VITE_API_URL` variable so frontend uses the backend |
| 4 | Push to `main` or create a release → checks, then backend, then frontend deploy. To update Azure DB: deploy backend (push to `main` or run "Build and deploy to Azure Static Web Apps" manually). |
| 5 | Check Static Web App URL, backend Swagger, and login from the site (see §6 checklist) |

**Cost:**  
- **Static Web App** Free tier: $0/month.  
- **Azure SQL** Basic: paid. **App Service** uses **B1** (Basic, paid) with **Always On** by default (`-AppServicePlanSku` takes B1 or above). Not F1: the sequence, reminder and SLA jobs run inside the web app, and a Free plan unloads it when idle, so those jobs stop until someone opens the app.
- To check an existing deployment: `az appservice plan show -g <resource-group> -n <plan> --query sku.name` should be B1 or above, and `az webapp config show -g <resource-group> -n <web-app> --query alwaysOn` should be `true`. To fix one: `az appservice plan update -g <resource-group> -n <plan> --sku B1`, then `az webapp config set -g <resource-group> -n <web-app> --always-on true`.

**Quota:** If App Service Plan creation fails with *"Operation cannot be completed without additional quota"*, your subscription has no App Service (Free/Basic) quota in that region. Either request a quota increase (Azure Portal → Subscriptions → your subscription → Usage + quotas → App Service), or run the script in another region (e.g. `-Location eastus`) where you have quota.
