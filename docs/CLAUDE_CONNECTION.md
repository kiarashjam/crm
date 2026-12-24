# Claude, with one's own account

The team can use CadenceE from Claude: look things up and, where that is allowed, make a few changes.
Each person connects their own account, for one workspace, and Claude can do no more there than that
person. **It is closed until `ASSISTANT_HUB_URL` is set**, and then in each workspace until somebody who
runs the platform opens it there: **Settings → Claude → Claude for the team**, off by default.

This is not the CRM's own assistant (`/api/agent`), and not the workspace's MCP key, which reads as
the workspace's owner whoever holds it. Both work as before.

## How somebody connects

Between Claude and CadenceE stands a small server of the company's own, the hub. The company's other
systems have the same addresses, so the hub treats them all alike.

| Step | Request | What happens |
|---|---|---|
| 1 | `/connect-claude/{challenge}` in the browser | The hub keeps a secret and sends its SHA-256, the challenge. The person signs in as always and comes back to this page (`pageToResume`). |
| 2 | `GET /api/assistant` | Who is signed in, their workspaces and which of them are open to Claude, and what is connected now. |
| 3 | `POST /api/assistant/allow` `{ challenge, access, place }` | They press **Allow**. `access` is `read` or `change`, `place` the workspace's id. It takes a sign-in of the last ten minutes. The answer sends the browser to the hub with a one-time code (`AuthChallenges`, two minutes). |
| 4 | `POST /api/assistant/connect` `{ code, verifier }` | The hub trades the code and its secret for a key of ninety days. The connection is a row in `AssistantConnections`, which holds only the key's SHA-256. |
| 5 | `POST /api/assistant/session` `{ key, access }` | The hub opens a session: the CRM's own token, ten minutes long and marked as Claude's. |

`/connect-claude` without a challenge shows what is connected. **Disconnect** there
(`DELETE /api/assistant`) ends all of the person's connections.

## What a session of Claude's can reach

`AssistantGate` checks every request that carries one:

- **Only the addresses in `AssistantAddresses.cs`**: one list for looking things up, one more for
  changes. Everything else is refused, also an address that somebody adds next year.
- **Only while the connection stands**, asked of the database each time. A new password, a disconnect,
  leaving the workspace, closing the workspace to Claude, a new `Jwt__SecretKey` or ninety days end it,
  for open sessions too. Somebody who left and is added again connects again.
- **Only the workspace it was allowed for.** The workspace is in the token. `X-Organization-Id` does
  not count.

After that come the usual rules, unchanged: the person's role, the modules, private deals, and the
workspace's single sign-on rule, by how the person had signed in when they pressed Allow.

Three answers are shorter than the person's own (`AssistantAnswers`). The club's day and the morning
brief say how many members owe something, not who or how much. Tasks come without their description:
in the task that the club's rules make for a member at risk, it says what they owe.

What Claude adds stands under the person's name. The record's history has a line for each task, note,
call and meeting that came this way, by "Anna Muster (Claude)".

## Opening and closing it

The two settings are in [SECRETS_SETUP.md](../SECRETS_SETUP.md), section 5d. The hub belongs to one
company, and CadenceE has other customers. So only an account of `PLATFORM_ADMIN_EMAILS` that manages
the workspace's settings can open it to Claude. Anybody who manages them can close it. Before it opens,
the page names the workspace and the address of its owner: two workspaces can have the same name.

| To stop | Do this |
|---|---|
| One person | They press **Disconnect** on `/connect-claude`. A new password does it too. |
| One workspace | Turn **Claude for the team** off. Its connections are over: if it is turned on again, it starts with nobody connected. |
| Changes, everywhere | Remove `ASSISTANT_CHANGES`. Every connection then only looks things up. |
| Everything | Remove `ASSISTANT_HUB_URL`. That is a pause: connections work again when it is set again. |
| Everything, for good | Replace `Jwt__SecretKey`, as after a leak. It signs everybody out, members in their portal too, and every connection is over. Never put an old one back: what was over because of the change would work again. |

## Adding an address

1. Read its whole answer, for an owner of a busy workspace. Whoever steals a session can read all of
   it. Never add one that returns passwords, keys, bank details, salaries, health information or who owes
   what, or that pays, deletes, exports, manages accounts or writes to many people.
2. Put it in `AssistantAddresses.cs`, written as in the controller, and in the hub's `test/crm.test.ts`.
3. Run `AssistantDoorTests`. They try every address of the API with a session of Claude's.

## Refusals

The hub acts on `errorType`, never on the message.

| `errorType` | Status | When |
|---|---|---|
| `not_open` | 403 | The setting is empty, or this workspace is not open to Claude |
| `platform_admins_only` | 403 | Opening a workspace to Claude, by somebody who does not run the platform |
| `invalid` | 400 | The code or its secret is wrong, used or too old |
| `connection_ended` | 401 | The key or the session is no longer good, whatever the reason |
| `changes_off` | 403 | A session for changes, but changes are off or were not allowed |
| `sign_in_again` | 403 | Allow, more than ten minutes after signing in |
| `sso_required` | 403 | Allow, in a workspace that wants a sign-in with Google or Microsoft |
| `not_for_assistant` | 403 | An address that is not on the list |

`connect` and `session` answer 429 after 600 requests from one address in ten minutes: the address the
request came from, not the one of the platform's proxy in front of the API. While the database does not
answer, every address says so with 503, or with 500 when the database is just going down. The hub treats
both alike, and its next try works again.

## Trying it on your own machine

Start the API with `ASSISTANT_HUB_URL=https://claude.example.com` and `ASSISTANT_CHANGES=true`. The page
then works up to **Allow**, which sends the browser to that invented address with the code. The tests go
the rest of the way without a browser: `AssistantDoorTests`, `AssistantDoorOnSqlServerTests` (they need
SQL Server) and `MemberLookupTests`, and `ConnectClaude.test.tsx` and `McpSetup.test.tsx` for the pages.
