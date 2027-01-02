# Claude, with one's own account

The team can use CadenceE from Claude: look things up and, where that is allowed, make changes, each
after a yes ([the whole list](#what-claude-can-do-for-somebody)). Each person connects their own account,
for the workspaces that they tick, and Claude can do no more there than that person. **It is closed until
`ASSISTANT_HUB_URL` is set**, and then in each workspace until somebody who runs the platform opens it
there: **Settings → Claude → Claude for the team**, off by default.

This is not the CRM's own assistant (`/api/agent`), and not the workspace's MCP key, which reads as
the workspace's owner whoever holds it. Both work as before.

## How somebody connects

Between Claude and CadenceE stands a small server of the company's own, the hub. The company's other
systems have the same addresses, so the hub treats them all alike.

| Step | Request | What happens |
|---|---|---|
| 1 | `/connect-claude/{challenge}` in the browser | The hub keeps a secret and sends its SHA-256, the challenge. The person signs in as always and comes back to this page (`pageToResume`). |
| 2 | `GET /api/assistant` | Who is signed in, their workspaces and which of them are open to Claude, and what is connected now. |
| 3 | `POST /api/assistant/allow` `{ challenge, access, places }` | They press **Allow**. `access` is `read` or `change`, `places` the ids of the workspaces that are ticked: every one that is open to Claude, unless they leave some out, and ten at most. It takes a sign-in of the last ten minutes. The answer sends the browser to the hub with a one-time code (`AuthChallenges`, two minutes). |
| 4 | `POST /api/assistant/connect` `{ code, verifier }` | The hub trades the code and its secret for keys of ninety days, one for each of these workspaces. Each is a connection of its own, a row in `AssistantConnections`, which holds only the key's SHA-256. |
| 5 | `POST /api/assistant/session` `{ key, access }` | The hub opens a session in the workspace of this key: the CRM's own token, ten minutes long and marked as Claude's. With it come whose it is (`account`: id, address and name as they are today) and the names of all workspaces that the person belongs to now, so that Claude can say where it did not look. |
| 6 | `POST /api/assistant/end` `{ key }` | The hub needs a key no longer, for example because the person disconnected CadenceE in Claude. The one connection of this key ends at once, its open session too. The answer is 204 for every key, also for one that has ended or that nobody has. |

What they ticked is allowed together or not at all: with a part of it, Claude would miss records, and
nobody would know. After that, each connection stands by itself. Leaving one workspace, or one that is
closed to Claude, ends nothing in the others. `/connect-claude` without a challenge shows what is
connected. **Disconnect** there (`DELETE /api/assistant`) ends all of the person's connections, and what
they allowed a moment ago; `end` only the one of its key.

Somebody with several workspaces gets links that name theirs, such as `/tasks?workspace=…`. The app
changes to that workspace before it shows the page (`OpenInWorkspace`), if they belong to it.

## What a session of Claude's can reach

`AssistantGate` checks every request that carries one:

- **Only the addresses in `AssistantAddresses.cs`**: one list for looking things up, one more for
  changes. Everything else is refused, also an address that somebody adds next year.
- **Only while the connection stands**, asked of the database each time. A new password, a disconnect,
  leaving the workspace, closing the workspace to Claude, a new `Jwt__SecretKey` or ninety days end it,
  for open sessions too. Somebody who left and is added again connects again.
- **Only the workspace of its connection.** The workspace is in the token. `X-Organization-Id` does
  not count.

After that come the usual rules, unchanged: the person's role, the modules, private deals, and the
workspace's single sign-on rule, by how the person had signed in when they pressed Allow. That rule holds
for every address that reads or changes the workspace, also for those made for Claude, and in the person's
own browser as well. Only the door itself, the steps above and `DELETE /api/assistant`, belongs to no
workspace and stays outside it.

Some answers are shorter than the person's own. `AssistantAnswers` takes out who owes what: the morning
brief says how many members owe something, not who or how much, and tasks come without their description,
because in the task that the club's rules make for a member at risk it says what they owe. The addresses
under `/api/assistant/look/` never read such things in the first place.

**Never in an answer:** what a member owes, was charged, paid or has as credit; why a member is at risk, and
their complaints and concerns; notes about members and applications, and whether there are any, but for the
card of a renewal; a member's household, their own address, phone and email (the linked contact shows them,
where the person may see that contact) and their tags, but for the answer to a change of these; passwords, keys
and the text of a contract. **Said to be there, but not shown**, because silence would be taken for "none":
which of phone and email a member has (`onlyInTheApp`), whether something is written on the card of a renewal,
whether a guest of an event has an email, whether a company's membership has a fee, notes and a reason why it
does not renew, and whether a private event has a menu, a note, or was asked for a deposit. That a member is at
risk, or to watch, is shown to everybody in the workspace, as on the member's page.

What Claude adds stands under the person's name. The record's history has a line for each task, note,
call, meeting and change that came this way, by "Anna Muster (Claude)".

## What Claude can do for somebody

**Look up**, with the addresses made for it (`POST /api/assistant/look/…`) and a few of the app's own:

| Question | Address |
|---|---|
| Find somebody or something, also when a name is spelt as it was heard. A member comes with the last visit, what they come for next and a renewal within 30 days, and the one who fits best with where their phone number stands (`MemberGlance`); a guest of an event, who has no page, is found as the event, and a colleague by their whole address too | `search` (`Search.cs`: the same file is in the other systems that Claude looks through, so change it in all of them or in none) |
| One record with everything that belongs to it, of a member also what they booked and which events they missed | `GET record/{kind}/{id}` |
| Leads and deals, filtered, added up, in groups (stages in the order of their pipeline), page by page. Of a lead also how our contract with them stands (`ContractStand`), who is closest to one, and who asked for something (`askedFor`) | `leads`, `deals` |
| Companies by name, town or industry, each with whom to ask for, its open and won deals and the last contact | `companies` |
| What there is to do: tasks, the next step of each lead, whom to call first and why, meeting requests, contracts that were sent out or declined, emails of sequences that still go out | `work` |
| The club: members in numbers, at the start of a period and at its end, who has not been here for a while, anniversaries, events, who comes, who gave a place back and how many the room holds, spaces, when they are free and what comes before and after, bookings and, for up to a month, how many people come on each day, which bookings were cancelled in a period and by whom, renewals with who marked them, when, how the last contact came about, the new end, and that something is written on the card, applications and how long they wait, visits, company memberships, private events and whether they fit into their rooms | `club` |
| What is new, the figures of the recap email, what one colleague did in a period, why leads and deals were lost | `news`, `recap`, `colleague`, `reasons` |
| Which people of a list are in the workspace already, up to 500 at once | `known` |
| Calls, notes and emails; who changed what, a new lead and its contact as one line, on request each person once or one kind of record | `activity`, `changes` |
| The workspace's own words, such as its stages and sources, and the colleagues: who can get work, who may delete records and who sees every deal. Two of one name come with their address, here and in the search: the whole team sees it on the page Team | `GET choices`, `GET people` |

The same words mean the same in all of them, and what is not known is said to be not known:

- **Whose it is.** A lead, a deal or a task that is given to nobody belongs to whoever made it, as My Work has it
  (`WorkScope`). Lists of leads and deals count these aside (`givenToNobody`), for each colleague too: leads of the
  website are made under the owner's name. The filter "Assigned to me" of the page Leads leaves them out.
- **A contract by the tracker.** Some contracts did not go out from CadenceE, and only the tracker of the lead knows
  of them. Who has one of these, or did not sign it, is named beside the list (`byTracker`), also after the lead
  became a deal, for as long as that is open. With a draft of theirs in CadenceE the answer says so: it may never
  have gone out. Where a contract of CadenceE has ended and the tracker names a later day, another one went out
  since, and the tracker counts.
- **Days left** of a membership are days of the workspace's calendar: one that ends today has none left and has
  not lapsed, on the renewals page too (`ClubRenewalService`).
- **Who will not renew and who renewed** is news of the membership itself, not of a locker or a berth, and only while
  the renewals page still says so: a date that moved on, or a member who left, outranks the mark (`RenewalMarks`).
- **What somebody did themselves** is a number in their news. The decisions on applications, the renewals, the deals won
  and lost and the bookings cancelled are named too, apart from what others did, the newest five of each.
- **Words** narrow a list with numbers to what has each of them as it is written, "Mueller" being "Müller" too
  (`LookWords`). Names that only sound alike are not in it, and the answer names them. In what was said and
  changed the words count as they sound, as in the search, without "de" or "with". Several wordings can be given,
  for people write in three languages: one that fits is enough.
- **Who asked for something** (`askedFor`) is told by what a lead wrote, in the first message, by email or with a request
  on the website, and by what the team wrote down of a talk, also since they became a contact. All words of one wording
  have to stand in the same text. Where they work, where they came from, what kind of entry it is and what we wrote to
  them say nothing about it. Who last asked more than 30 days ago is counted apart, and stands last by score.
- **Last contact** is the last thing that the team really did (`LastTalks`): a call, also one that nobody answered, a
  meeting that took place, an email that somebody wrote, on the person or on a deal of theirs, an answer in the
  tracker with a day, or a contract that went out: by the contract itself, and by the tracker only where that is what
  tells how the contract stands. It says what it was and who did it. What they wrote themselves and the last note
  stand beside it, told apart. No contact is a status without a day, an email that the workspace sent by itself, and
  a meeting that they missed, that was cancelled or that is still to come.
- **Quiet** is a deal that the board shows as quiet, with the number of days of its pipeline (`StaleDeals`).
- **Left alone since** is the day of the last contact, or else the day a lead came.
- **Whom to call first** (`AssistantWorkReads.Calls`): whoever has our contract and has not signed, the longest
  waiting first, then who asked for something, then who was tried and not reached, the new ones, and the ones that were left alone. Not on it is who has
  signed, also while our own signature is missing, whose contract was declined or voided, who asked not to be
  contacted, who has a meeting or a call planned, and who was spoken to today: the answer says how many and why.
- An email of which nobody noted who sent it is in the list for both directions, and says so.
- **A reason to call** that the tracker gives, such as a day on which they were to hear from us, is over once they were
  reached. How many of those days have passed is counted beside the list. The last note is said with its title, for many a
  call is only written down in one.
- **A task about a member** has no member of its own. It is found by their contact, by their name in the title, or by the
  rule or the risk list that made it (`TaskMembers`), and then it says for whom it is: "Invite them for a coffee" names
  nobody.
- **Never contacted** is counted by what was put down, and not by the status: beside the leads that wait for a first
  answer, and where a list goes by the last contact. The answer says how many of them have a note, which can tell of
  a call.
- **How many people come on a day** counts all bookings of that day, whatever state the list beside it was asked for.
  Where nobody was ticked off at an event, that is said in words: "0" would say that nobody came.
- **A company's membership** that was ended by hand ends on that day, and not on the one on which it would have renewed.

**Change**, each time after the person said yes in Claude to the exact change:

- tasks: make, change, finish, hand over, write a comment; notes, calls and meetings: write down, correct one's own
- leads: make, correct, move a step, hand over, also up to 200 at once (`leads/owners`: only who has them changes,
  through the service of the app's own bulk change, and the answer says who had them before)
- deals: make, correct, move, win, lose; contacts and companies: make, correct; tags
- answer a meeting request; stop or continue the emails of a sequence
- book, move, confirm or cancel a space; sign somebody up for an event or off; mark a renewal as contacted or at risk
- move an application under review, onto the waiting list, to a no, or open it again (`applications/{id}/step`). The
  applicant gets no message. What the person says with it is added below the committee's notes, which are not shown
- check a member in, with the number of guests. The loyalty points follow, as in the app. Whoever may delete
  records can take a check-in back for a day (`POST /api/visits/{id}/take-back`), and the points go with it

**What a change sets off.** A lead that moves can wake the workspace's rules, and a rule can write to a
customer. So the hub first asks `effects`, which works out a change without saving it and names every
rule, email, task, charge and message that would follow. The person reads that in the question. It says too
when such an email names neither a day nor a time (a rule has no placeholder for them, so only its own words
could), and whether email goes out at all: without a mail server it waits in the outbox. Where a private deal
would be out of the person's sight afterwards, it says that too (`out_of_sight`). A change
that starts no rule (a booking moved, somebody signed off, a renewal marked, a tag on a member) is asked
about there too: what the person's role or Claude may not do is refused before anybody is asked.

**What stays in the app**, although the person may do it there:

- any record: deleting, merging and archiving it; its files and the workspace's own fields (of a lead, a deal, a
  contact or a company Claude reads the names of the files and what the fields say); who belongs to whom, such as a
  spouse, a parent or a household; imports and exports
- sales: turning a lead into a customer, or back; who introduced a lead that is there already; that somebody may be
  written to again; who may see a deal, and its products; contracts, signatures and deposits; the description and the
  notes of a task that is there already
- writing to people: an email, a newsletter, a campaign, an invitation to an event or to choose a time to meet, a
  message to a member; starting somebody in the emails of a sequence, or taking them out for good (Claude sees who is
  in one, and can hold and continue it)
- members: making or changing one; a new application, and the yes to one; renewing or ending a membership, a
  company's too, and what is written on the card of a renewal; who referred them; their own portal, from the
  invitation to signing them out; what they agreed to; complaints and concerns; loyalty points given by hand
- the club: making, changing, publishing or cancelling an event, a private one too; who came to a booking or an event,
  no-shows, and who gets a seat from the waiting list; giving a booking to somebody else, its notes, and one that is
  over; a new space and its hours
- money: charges, payments and invoices, tabs at the bar, gift cards, donations
- the workspace: settings, users and what they may do, rules, sequences, templates, price lists, and new words of its
  own, such as a stage or a tag

`AssistantWorkChanges` and `AssistantClubChanges` say which fields of an open address Claude may not touch.

## Opening and closing it

The two settings are in [SECRETS_SETUP.md](../SECRETS_SETUP.md), section 5d. The hub belongs to one
company, and CadenceE has other customers. So only an account of `PLATFORM_ADMIN_EMAILS` that manages
the workspace's settings can open it to Claude. Anybody who manages them can close it. Before it opens,
the page names the workspace and the address of its owner: two workspaces can have the same name. From then
on the public privacy page of that workspace names Claude (Anthropic) among those who process its data.

| To stop | Do this |
|---|---|
| One person | They press **Disconnect** on `/connect-claude`, or disconnect CadenceE in Claude. A new password does it too. |
| One workspace | Turn **Claude for the team** off. Its connections are over: if it is turned on again, it starts with nobody connected. |
| Changes, everywhere | Remove `ASSISTANT_CHANGES`. Every connection then only looks things up. |
| Everything | Remove `ASSISTANT_HUB_URL`. That is a pause: connections work again when it is set again. |
| Everything, for good | Replace `Jwt__SecretKey`, as after a leak. It signs everybody out, members in their portal too, and every connection is over. Never put an old one back: what was over because of the change would work again. |

## Adding an address

1. Read its whole answer, for an owner of a busy workspace. Whoever steals a session can read all of
   it. Never add one that returns passwords, keys, bank details, salaries, health information or who owes
   what, or that pays, deletes, exports, manages accounts or writes to many people.
2. Put it in `AssistantAddresses.cs`, written as in the controller. When the hub uses it, add the fields it
   reads to `HubFieldsTests`, so that nobody takes one away without noticing.
3. Run `AssistantDoorTests`. They try every address of the API with a session of Claude's, and every one under
   `/api/assistant` in a workspace that requires single sign-on.

## Refusals

The hub acts on `errorType`, never on the message.

| `errorType` | Status | When |
|---|---|---|
| `not_open` | 403 | The setting is empty, or one of these workspaces is not open to Claude |
| `platform_admins_only` | 403 | Opening a workspace to Claude, by somebody who does not run the platform |
| `invalid` | 400 | The code or its secret is wrong, used or too old |
| `connection_ended` | 401 | The key or the session is no longer good, whatever the reason |
| `changes_off` | 403 | A session for changes, but changes are off or were not allowed |
| `sign_in_again` | 403 | Allow, more than ten minutes after signing in |
| `sso_required` | 403 | Allow, in a workspace that wants a sign-in with Google or Microsoft |
| `not_for_assistant` | 403 | An address that is not on the list |

What the app itself refuses comes in the app's own words, with its `errorCode`: `Sso.Required` (403), for
example, once a workspace requires single sign-on and the person had signed in another way to press Allow.
`Module.Off` (403) is the answer to whoever asks for something of Sales or of the Club while that is switched off
in the workspace, also for one record or its history, and whether that record is there or not. A search leaves
such a part out, and names in `looked` the kinds that it went through.

`connect`, `session` and `end` answer 429 after 600 requests from one address in ten minutes: the address the
request came from, not the one of the platform's proxy in front of the API. While the database does not
answer, every address says so with 503, or with 500 when the database is just going down. The hub treats
both alike, and its next try works again.

## Trying it on your own machine

Start the API with `ASSISTANT_HUB_URL=https://claude.example.com` and `ASSISTANT_CHANGES=true`. The page
then works up to **Allow**, which sends the browser to that invented address with the code. The tests go
the rest of the way without a browser: `AssistantDoorTests` and `AssistantDoorOnSqlServerTests` (they need
SQL Server), `Assistant…Tests` beside them for what Claude can ask and change, and `ConnectClaude.test.tsx`
and `McpSetup.test.tsx` for the pages.
