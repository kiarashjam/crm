# Tasks (`/tasks`)

List tasks with filters (All, Pending, Overdue). Create, edit, and toggle complete; optionally link to lead or deal.

- **API:** `getTasks` (with `overdueOnly` when filter is overdue), `createTask`, `updateTask`, `getLeads`, `getDeals` (for dialog).
- **State:** tasks, loading, filter, dialog (create/edit), lead/deal lists for dropdowns.
- **Who can be given a task:** a member of the workspace; for a task on a private deal, one who may see that deal. The server refuses anybody else (`400 Link.AssigneeCannotSeeDeal`), and the page shows its words and keeps the form open.
- **Conventions:** Toasts use `messages` (e.g. `messages.success.taskCreated`, `messages.task.completed`). Data load uses `cancelled` cleanup on unmount.
