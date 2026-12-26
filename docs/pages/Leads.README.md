# Leads (`/leads`)

List, search, create, edit, delete, and convert leads. Used for CRM lead management.

- **API:** `getLeads`, `getCompanies`, `createLead`, `updateLead`, `deleteLead`, `convertLead` (to contact/deal).
- **State:** leads, companies, loading, search, dialog (create/edit), delete confirm, convert dialog.
- **Conventions:** Toasts use `messages` (e.g. `messages.success.leadCreated`, `messages.errors.generic`). Search shows count and no-results hint. Data load uses `cancelled` cleanup on unmount.
- **Convert:** Convert lead to contact and/or deal via dialog; uses backend `/api/leads/{id}/convert` when `VITE_API_URL` is set.
- **When a lead may be converted:** a workspace setting (Settings › Team, "Converting a lead", off by default; `convertNeedsDeposit` on the organization). When it is on, a lead is converted only once its signature and its deposit are recorded, each with its date (phases 4 and 5). The server refuses anything else with `409 Lead.NotReadyToConvert`; the list and the lead page say what is missing before the click. When the deposit is recorded, the lead page asks "Convert this lead now?", whatever the setting.
- **Undo a conversion:** "Undo conversion" on a converted lead's page (`POST /api/leads/{id}/unconvert`). The lead is open again and nothing is deleted: the contact and the deal stay. The deal that stays no longer points back to the lead until the lead is converted into that deal again, so its contract and welcome letter find no lead in the meantime. Where that deal is a private one, only someone who may open it can undo the conversion (`404 Deal.NotFound` otherwise). The audit trail records it as "Conversion undone".
- **A converted lead's phases stay editable**, for a signature or a deposit recorded afterwards. Nothing else on it is: the server accepts only `pipelineState` on a converted lead.
- **Empty list:** a search or filter that finds nothing says "No leads match", with "Search converted leads too" (the list opens on Active, which hides converted leads). "Start Building Your Pipeline" is shown only when nothing narrows the list.
