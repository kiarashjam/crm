# Cadence CRM - Documentation

This folder contains consolidated project documentation organized by topic.

## Quick Start

| Doc | Description |
|-----|-------------|
| [../RUN_FROM_SCRATCH.md](../RUN_FROM_SCRATCH.md) | Run the app without external dependencies |
| [../LOCAL_DEV.md](../LOCAL_DEV.md) | Full local development setup |
| [../DEPLOY.md](../DEPLOY.md) | Deploy to Azure |

## Project Overview

| Doc | Description |
|-----|-------------|
| [../PROJECT_ASPECTS.md](../PROJECT_ASPECTS.md) | Every aspect of the project in one place |
| [../PROJECT_STRUCTURE_REPORT.md](../PROJECT_STRUCTURE_REPORT.md) | Folder structure analysis and recommendations |
| [../backend/README.md](../backend/README.md) | Backend architecture (Clean Architecture, EF Core) |
| [INTEGRATION_API.md](./INTEGRATION_API.md) | Read-only JSON routes for systems linked to an organization (BMS, BonApp admin) |
| [CLAUDE_CONNECTION.md](./CLAUDE_CONNECTION.md) | Using CadenceE from Claude with one's own account: how it works, how to open and close it |

## Reports

Detailed analysis reports:

| Report | Description |
|--------|-------------|
| [reports/README.md](./reports/README.md) | Index of all reports |
| [reports/FRONTEND_PAGES_REPORT.md](./reports/FRONTEND_PAGES_REPORT.md) | All routes, pages, and their purpose |
| [reports/BACKEND_CODE_QUALITY_AND_STANDARDS_REPORT.md](./reports/BACKEND_CODE_QUALITY_AND_STANDARDS_REPORT.md) | Backend quality metrics and standards |
| [reports/FRONTEND_QUALITY_IMPROVEMENT_REPORT.md](./reports/FRONTEND_QUALITY_IMPROVEMENT_REPORT.md) | Frontend quality improvements |
| [reports/SALES_CRM_CORE_GAP_REPORT.md](./reports/SALES_CRM_CORE_GAP_REPORT.md) | CRM features implemented vs gaps |
| [reports/USER_FLOWS_REPORT.md](./reports/USER_FLOWS_REPORT.md) | User journey documentation |
| [reports/FLOWS_BACKEND_DATABASE_VERIFICATION.md](./reports/FLOWS_BACKEND_DATABASE_VERIFICATION.md) | Backend-database alignment |

## Page Documentation

Individual page documentation (moved from src/app/pages/):

| Page | Doc |
|------|-----|
| Homepage | [pages/Homepage.README.md](./pages/Homepage.README.md) |
| Dashboard | [pages/Dashboard.README.md](./pages/Dashboard.README.md) |
| Leads | [pages/Leads.README.md](./pages/Leads.README.md) |
| Pipeline | [pages/Pipeline.README.md](./pages/Pipeline.README.md) |
| Tasks | [pages/Tasks.README.md](./pages/Tasks.README.md) |
| Activities | [pages/Activities.README.md](./pages/Activities.README.md) |
| Contacts | [pages/Contacts.README.md](./pages/Contacts.README.md) |
| Companies | [pages/Companies.README.md](./pages/Companies.README.md) |
| Settings | [pages/Settings.README.md](./pages/Settings.README.md) |
| Templates | [pages/Templates.README.md](./pages/Templates.README.md) |
| History | [pages/History.README.md](./pages/History.README.md) |

## Presentation Reports

See [../presentation/](../presentation/) folder for stakeholder-ready reports:

| Report | Description |
|--------|-------------|
| [01-HOW-THE-SYSTEM-WORKS-AND-SALES-USAGE.md](../presentation/01-HOW-THE-SYSTEM-WORKS-AND-SALES-USAGE.md) | System overview |
| [05-BLUEPRINT-GAP-REPORT.md](../presentation/05-BLUEPRINT-GAP-REPORT.md) | CRM blueprint comparison |
| [07-BACKEND-FRONTEND-ACCESS-VERIFICATION.md](../presentation/07-BACKEND-FRONTEND-ACCESS-VERIFICATION.md) | Backend-frontend alignment |

## Coding Standards

See [../.cursor/rules/](../.cursor/rules/) for coding standards:

| Rule | Description |
|------|-------------|
| [backend.md](../.cursor/rules/backend.md) | C# / ASP.NET Core standards |
| [frontend.md](../.cursor/rules/frontend.md) | React / TypeScript standards |
| [testing.md](../.cursor/rules/testing.md) | Testing guidelines |

## Configuration

| Doc | Description |
|-----|-------------|
| [../SECRETS_SETUP.md](../SECRETS_SETUP.md) | GitHub and Azure secrets |
| [../.env.example](../.env.example) | Environment variables template |
