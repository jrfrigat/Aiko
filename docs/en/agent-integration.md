# Aiko - Agent Integration

Aiko connects Claude Code, Codex, Cursor, ZCode, Cline and OpenCode through a per-project MCP endpoint.

## MCP endpoints

Each project gets a Streamable HTTP MCP endpoint:

```text
http://127.0.0.1:<port>/mcp/projects/<handle>
```

`<handle>` is the project's readable slug - the same one the UI's URLs carry. The daemon resolves a project
by its handle or by its id, so an endpoint written before slugs existed keeps working.

A daemon-level endpoint (no project) exposes global operations:

```text
http://127.0.0.1:<port>/mcp
```

Clients without reliable Streamable HTTP use the stdio proxy:

```text
aiko-stdio --url http://127.0.0.1:<port>/mcp/projects/<handle>
```

## The tool set

- **Project context** - `aiko_get_project_context`, `aiko_open_ui`. The context arrives as one content block
  per section and takes a `section` argument, so a part of it - the rules, the git policy, the links, the
  scoring tables, the card types - can be read on its own rather than with the whole document; `aiko_list_links`
  returns the linked projects alone, a few lines that survive an answer the client shortens.
- **Reading the project's state** - `aiko_list_board`, `aiko_list_work_queue`, `aiko_get_settings`. These are
  how an agent finds out what the project says; opening a file under `.aiko` to learn it is a violation (a
  card whose subject *is* the `.aiko` format is the exception, and says so).
- **Cards** - `aiko_list_cards`, `aiko_get_card`, `aiko_create_card`, `aiko_update_card`,
  `aiko_estimate_card`, `aiko_move_card`, `aiko_take_card`, `aiko_link_cards`, `aiko_unlink_cards`,
  `aiko_add_comment`, `aiko_list_comments`. Linking cards that already have the edge returns the existing link;
  `aiko_unlink_cards` takes a link back by its id or by its ends and type. A creation answers with a compact
  card - its reference, kind, title, workflow, stage and revision - because echoing the whole card back is what a
  session's budget goes on when a breakdown makes dozens of them; pass `fullCard=true` for the whole card, or read
  it any time with `aiko_get_card`. `aiko_list_cards` answers with the active cards and answers thin, which is
  enough to find one; `search` matches an id or a title, `includeArchived` adds the archive for looking back, and
  `fullCards` asks for the whole documents - only for a small, filtered set, because the whole project's
  documents are not a list anybody reads by accident.
- **Card artifacts** - `aiko_get_card_artifact`, `aiko_save_card_artifact`: the Markdown beside a card
  (`issue.md`, `analysis.md`, `implementation.md`, ...). `aiko_get_card` already carries the list of paths and
  the text of `issue.md`, so the common read is one call.
- **Queue** - `aiko_list_commands`, `aiko_claim_command`, `aiko_finish_command`: the requests a screen placed
  for an agent, not to be confused with `aiko_list_work_queue`, which is the cards to work. The work queue
  also names the running cards whose files overlap an entry, and holds that entry back only while the
  project's scope-overlap policy is not `Allow`.
- **Execution** - `aiko_start_stage`, `aiko_report_progress`, `aiko_request_scope_expansion`,
  `aiko_complete_stage`, `aiko_pause_execution`, `aiko_handoff_execution`,
  `aiko_resume_execution`, `aiko_report_agent_state`, `aiko_report_commit`. What the project leaves to the
  user stays with the user: there is no tool to approve a commit, a run that waits for the user's decision on
  a commit or on scope is neither resumed nor completed by the agent, and `aiko_update_settings` refuses to
  change the execution policies.
- **Memory** - `aiko_search_memory`, `aiko_store_memory`, and the proposal queue `aiko_propose_memory`,
  `aiko_list_memory_candidates`, `aiko_resolve_memory_candidate`: an agent proposes and a person decides, and
  a proposed document reaches the memory only once approved.
- **Daemon (global)** - `aiko_init_project`, `aiko_list_projects`, `aiko_list_templates`,
  `aiko_create_card_in_project`, `aiko_list_linked_work` (what the linked projects hold for this one),
  `aiko_link_project`, `aiko_unlink_project`, `aiko_doctor`,
  `aiko_verify_project`, `aiko_reindex`, `aiko_get_settings`, `aiko_token`, `aiko_backup`.

Tool descriptions instruct agents to fetch the project context first; the installed skills and
rules reinforce this per agent.

## Where work happens

A card starts in its type's `backlog` stage, and a card sitting there has no work in it yet: work belongs to
a stage execution, and a stage that ran is what leaves an execution, its artifacts and its history behind.
So the order is: create the card, start the stage you are working in with `aiko_start_stage` (the start moves
the card into that stage), do what that stage's instruction asks for, produce the artifacts it requires,
complete it with `aiko_complete_stage`, then move on. `aiko_move_card` advances a card one stage at a time
and refuses to leave a stage that was never run, so a card cannot be declared finished by moving it.
`aiko_start_stage` - and the board's own start - is held to the same rule, since a start moves the card: it
names a stage of the card's own pipeline that takes the card's kind and admits the agent, the stage the card
is in or the next one, and never a card in the archive. A person
dragging a card on the board is deliberately not held to that rule: the board is how a person corrects their
own board, and `aiko doctor` reports the cards that were pushed past a stage anyway.

**An unclear instruction is a question, not a task.** Before acting, check that the request, its scope and
the approach are clear. If anything is unclear, or would conflict with the architecture, compatibility or
the project's conventions, stop and ask the user clarifying questions and offer the alternatives with their
tradeoffs - do not carry out a weak instruction silently. Every stage instruction shipped with Aiko carries
the rule; the analysis and implementation stages state it in full, and the project context repeats it for
projects whose workflows predate the template.

Every write moves the card's revision, starting and completing a stage included, and the execution tools
answer with `cardRevision` and `cardStageId` beside the execution, so the next estimate or move names the
revision the card has now. A stale revision is refused with the current one and the way back to it (read the
card again with `aiko_get_card`); an artifact conflict names both versions.

**One run is one stage.** A request in the chat is not a run: it creates a card in the backlog
(`aiko_create_card`, or `/aiko-create`) and stops there - the work begins when the user asks for it ("выполни",
`/aiko-run <cardId>`). An order is still a request: «поправь X» earns a card, not a run. The one exception is a
request that asked for the card and its work in the same breath - "создай и выполни", `/aiko-create --run`, or
words to that effect: then the card is not the whole answer, and the agent takes it into its first stage and works
it as `/aiko-run` does, one stage at a time. Absent such words the agent stops at the card; it never starts a
stage on its own initiative. That run performs
exactly one stage: `aiko_start_stage` for the stage the card is in,
the work, `aiko_complete_stage`, then stop. Running the card again while its stage is unfinished continues
that same run, so a half-finished stage is never stepped over, and starting the next stage is refused until
the current one is completed. `/aiko-run <cardId> --all` is the explicit exception: it walks the pipeline by
itself and descends into the card's children - creating the ones a container's stage calls for and working each
child to the end of its own pipeline before returning to its parent, with the parent's run parked so the whole
tree keeps one run slot - and even then it stops when a stage asks the user a question, when an agent fails or
hits its rate limit, when a stage's policy forbids an action, or when a required artifact cannot be produced.

A stage is completed only when its required artifacts are in place and the card was re-estimated during that
run: `aiko_complete_stage` refuses otherwise, because the readiness criterion is what says the work is done.
A project that defines no criteria has nothing to estimate and completes without the check.

A card can wait for another one: `blocks` is a directed relation - the blocking card is `sourceCardId`, the
waiting card `targetCardId` - and Aiko reads it rather than only storing it. `aiko_get_card` reports the
unfinished blockers in `blockedBy`, beside the card's own fields, and `aiko_start_stage` **refuses** a blocked
card, naming the blocking card and the stage it sits in. An agent that meets that refusal says so to the user
and offers the blocking card; it does not work around it. A blocker stops blocking when it reaches the last
stage of its own pipeline - the last stage is read from the workflow, so a type whose end is not called `done`
works too - and the relation is removed when the order no longer holds.

A project can be **linked** to other projects, and a link is a record rather than a bare id: what that project
is for, where its reference lives - a path or an address to its documentation, API index or entry point - when
work belongs there, and when it does not. The registry lives in `.aiko/links.json`; `aiko_list_links` returns it
on its own and `aiko_get_project_context` lists it under *Linked projects* for the agent working here, and the
project's *Linked projects* screen - the rail item beside *Project settings* - edits all four texts. Only the
first is required, so a link written before the others existed carries its sentence alone, and the entry an
agent reads is what tells it where a neighbour's documentation lives instead of leaving it to infer one from a
package this project happens to have installed. Work that belongs to a linked project is filed there
with `aiko_create_card_in_project`, passing `originProjectId` and `originCardId` so the receiving card records
where it came from - read that project's context first, because its card types, its stages and its rules are
its own. `aiko_link_project` and `aiko_unlink_project` (/aiko-link) write and remove a link; a project nobody
registered, and the project itself, cannot be linked.

A run is in one of five states the card page and the board show: **pending** (no run yet), **running**,
**paused** (paused, failed or rate-limited), **waiting for a decision** and **completed**. "Running" means the
agent reported it, not that its process is alive: Aiko never starts agents.

`aiko_get_project_context` also states the project's **git policy** - whether Aiko's `.aiko` tree is tracked
(`LocalOnly` ignores it and keeps it on the machine, `TrackProjectKnowledge` commits the project knowledge,
`Custom` leaves `.gitignore` to the person) - and its **commit policy** for the shared checkout: `Allow`
(make the commit and record it with `aiko_report_commit`), `Ask` (propose it and wait for the answer) or `Deny`
(do not commit). Aiko never creates a commit; it only records what an agent reports, and runs `git` only to read.

The card's feed is the notebook between stages: the project context asks the agent to read it with
`aiko_list_comments` before it works a stage and to post the outcome with `aiko_add_comment` before it completes
it - including what the next stage or agent will need - signed with its own adapter id, so what one stage
learned is not lost on the next.

## Authentication

The daemon authenticates its MCP endpoint with the local access token, so **every generated MCP entry
carries it** - without it the daemon answers `401` and the agent simply never sees Aiko:

- clients whose configuration holds headers (Claude Code, Cursor, ZCode, Cline, OpenCode) get
  `"headers": { "Authorization": "Bearer <token>" }`, written in the same shape the client's own CLI
  produces (Claude Code also gets its `"type": "http"` tag);
- Codex cannot hold a literal header, so its entry names the environment variable its own CLI writes:
  `bearer_token_env_var = "AIKO_TOKEN"`. Export `AIKO_TOKEN` with the value of `aiko token show` in the
  shell you start Codex from.

Because the token lives in those files, they must not be committed. Project initialization adds them to
`.gitignore` (`/.mcp.json`, `/.cursor/mcp.json`, `/.zcode/config.json`, plus the `.aiko` entry the git
policy already covers); for a project initialized earlier, add the lines by hand. The directories Aiko writes
agent files into (`/.cline/`, `/.clinerules/`, `/.codex/`, `/.agents/`, `/.opencode/`) are added too, because every install
and repair rewrites them. `AGENTS.md` and `CLAUDE.md` are not added: those are shared instructions, and Aiko
only puts a marked block in them.

`aiko doctor` reports a configuration whose endpoint is right but which carries no credential, and
`aiko repair --fix` rewrites it.

## Skills, commands and rules

Two channels, because a contract and a procedure are not the same thing. A **skill** is a procedure a model
loads when it judges the description relevant; a **rule** is read on every run, which is what the working
contract needs.

Project-scoped procedures (installed with `aiko agent install --project <id>`) are written as skills, and as
slash commands for the clients that have commands - Claude Code and ZCode:

`aiko-create`, `aiko-create-sub`, `aiko-estimate`, `aiko-run`, `aiko-run-all`, `aiko-commands`, `aiko-scope`,
`aiko-handoff`, `aiko-memory`, `aiko-status`, `aiko-ui`.

`/aiko-create <type> <description>` takes the card type as its first argument (`/aiko-create bug The
dropdown is empty`) and reads the project context to resolve it, so it covers every type without being
regenerated. The card is named by Aiko - a person never invents an id - and it is always created in that
type's backlog stage, because a card nobody has worked out has no business starting anywhere else. In the
same pass the agent estimates the card: it judges the size step and every criterion from the description
and calls `aiko_estimate_card`, so a card created from a command is never left unranked. The card also carries
the user's own wording in `request` - the raw request, not the reworked task - and the agent's description of
the work in `requirements`: the first is fixed once the card leaves the backlog, the second keeps changing and
every change is explained in the card's discussion. Alongside
`/aiko-create` the daemon installs one `/aiko-create-<type>` per card type the project defines -
`/aiko-create-story`, `/aiko-create-task`, and one for every type you add in the workflow editor. Those
per-type commands are a projection of the project's workflows: they are re-written when a type is created
or removed, and only for the agents already connected to that project.

`/aiko-create-sub <parentCardId> <type> <description>` is the same creation under an existing card: the
agent creates the sub-card, links it with `aiko_link_cards` passing the parent as `sourceCardId`, the new
card as `targetCardId` and `parent-child` as the relation type, and estimates it. The edge points from the
parent to the child, which is the direction the board reads as "this card belongs under that one".

`/aiko-estimate <cardId>` re-estimates a card on its own, which is what the card page's *Ask to estimate*
action hands to an agent. The agent reads the card and the project context (the size grid's descriptions
and each criterion's range) and calls `aiko_estimate_card` with the size step and the scores. The scores
are merged into the ones the card already carries, so re-scoring readiness alone keeps the rest
(`replaceScores` drops the ones left out). A score for a criterion the project does not define, or outside
that criterion's range, is refused with the criteria the project does accept, and nothing is written.

`/aiko-run <cardId> [stageId]` runs a card: it starts the stage with `aiko_start_stage`, does what that
stage's instruction asks for, produces its artifacts, reports progress and completes the stage. A stage id
names the stage to start, and the start moves the card into it - which is why there is no separate move
command. Nothing about it names a stage of a particular pipeline, so it works in any of them - the
per-stage commands it replaces (`/aiko-analyze`, `/aiko-implement`, `/aiko-review`, `/aiko-complete`) and
`/aiko-next-stage` all named stages of the default template, the same hardcoding card types no longer have.

`/aiko-commands` empties the project's command queue: the requests a person placed on a card for a
`command` agent. Aiko starts ACP instances itself by the launch mode, but it cannot start a command-only
agent, so the button on the card page writes a command into `.aiko/commands.json` and nothing else; this
procedure is what carries it out. The agent reads the queue
with `aiko_list_commands`, takes one command with `aiko_claim_command` (a refusal means another agent has
it, or the person placed it for a different agent), does what its action asks - `Start` calls
`aiko_start_stage` and then works the stage exactly as `/aiko-run` does, `Pause` and `Resume` call
`aiko_pause_execution` and `aiko_resume_execution`, `Answer` writes the text into the card's feed and wakes
the run - and closes it with `aiko_finish_command`, `completed` or `failed` with a message. An agent must
never leave a taken command open: the queue is what the person reads to see whether their request happened.

`/aiko-run-all` works the whole board: every card whose pipeline is unfinished, in board order, each driven
to the end of its own workflow. The order comes from `aiko_list_board`, which returns the same snapshot the
interface draws - the board's priority is computed from the card and its parent, so sorting the cards by
their own score would pick a different first card than the one at the top of the screen. A card that is
already finished is skipped, and so is one that waits for another card, which is read from the refusal of
`aiko_start_stage` rather than by walking the blocking graph in the procedure. A question for the person
does not stop the pass: the question goes into that card's feed, its run goes into `waiting-for-user`, and
the pass takes the next card. The pass stops when it cannot go on at all - a failure or rate limit, a
forbidden action, an artifact that cannot be produced - and a second run resumes where the first stopped
without any bookkeeping, because the board itself says what is left: finished cards are not picked again, a
card waiting for an answer is refused a restart by the same gate, and a card the pass stopped on continues
its own run. This is also what the board's *Work the board* button asks for: the button places a `RunBoard`
command the way the card page places a command for a card, and any agent that runs may take it.

Global skills/commands (installed with `aiko agent install --scope user`):

`/aiko-init [templateId]`, `/aiko-list-projects`, `/aiko-status`, `/aiko-doctor`, `/aiko-repair`, `/aiko-agents`,
`/aiko-settings`, `/aiko-token`, `/aiko-release [scheme-id]`, `/aiko-backup`, `/aiko-logs`, `/aiko-update`,
`/aiko-ui`.

`/aiko-update` hands an agent the update itself: `aiko --version` says what is installed, `aiko update --check`
says what a release offers and changes nothing, and `aiko update` resolves that release, verifies its published
checksum, replaces the installed binaries - rolling back if a step fails - and rewrites this machine's agent
integrations so they point at the daemon the new version runs. The data directory, the settings and the projects
are not touched. Updating replaces the running daemon, which ends the agent's own connection with it, so the
procedure names the moment as the person's to choose and asks them to restart their agents afterwards.

User scope is the machine-wide connection: it is what the dashboard's *Agents* card reports as
**connected**, and its Connect / Disconnect buttons write and remove exactly these files. The
project-scoped MCP entry is separate and per project, so an agent can be connected globally and still
need `aiko agent install --project <id>` for a particular project.

The behavior contract: any work item starts with a card; read context before acting; warn before
changing files outside the declared scope; report progress, actual files and commits through Aiko.
It is installed in the rule channel, not as a skill, because it has to hold whether or not a model decides
that a skill is relevant. The project context lists every card type the project defines with the stages of
its pipeline, so a type
added in the workflow editor is one an agent can create immediately. It also carries the project's
initialization instruction when its template came with one, which is what an `/aiko-init` run finishes by
carrying out.

## Parity: skill, tool, UI

The same work is reachable from an agent, over MCP and - for most of it - from the board. Where the UI
has no path yet, the table says so rather than pretending the sets are already equal.

`aiko_open_ui` returns a page address directly: `/p/<handle>/board` for the project and
`/p/<handle>/cards/<cardId>` for a card, always with the project's readable handle. A link an agent hands
over is therefore the same address the UI links to itself, not a second form of it.

| Action | Agent skill | MCP tool | UI |
| :-- | :-- | :-- | :-- |
| Register a project from a chosen template | `/aiko-init [templateId]` | `aiko_list_templates`, `aiko_init_project` | Dashboard - *Add project* (folder browser + template select) |
| List projects | `/aiko-list-projects` | `aiko_list_projects` | Dashboard - project list |
| Open the board | `/aiko-ui` | `aiko_open_ui` | `aiko ui`, or the URL in the app bar |
| Create a card of any type the project defines | `/aiko-create <type> <description>`, `/aiko-create-<type>` | `aiko_create_card`, `aiko_create_card_in_project`, `aiko_estimate_card` | Board - *Create card* |
| Create a sub-card under a card | `/aiko-create-sub <parentCardId> <type> <description>` | `aiko_create_card`, `aiko_link_cards`, `aiko_estimate_card` | Board - *Create card*, linked on the card page |
| Read the board | `/aiko-status` | `aiko_list_cards`, `aiko_get_card` | Board, and the card as its own page |
| Edit a card | — | `aiko_update_card` (pass `projectId` to amend a linked project's card, under the same policy and `userConfirmed` as a hand-over) | Card page - *Save card* |
| Estimate a card's size and scores | `/aiko-estimate <cardId>` | `aiko_estimate_card` | Card page - *Ask to estimate* |
| Move a card between stages | `/aiko-run <cardId> <stageId>` | `aiko_move_card` | Drag a card between columns |
| Start a stage | — | `aiko_start_stage` | Card page - *Start stage*: pick a configured instance and start; the launch mode decides whether the process starts, waits for *Launch agent*, or is left to you |
| Report progress | `/aiko-run` | `aiko_report_progress` | Card page - execution history |
| Request scope expansion | `/aiko-scope` | `aiko_request_scope_expansion` | Card page - declared vs actual files |
| Hand off to another agent | `/aiko-handoff` | `aiko_handoff_execution` | Card page - execution history; an automatic run hands off by itself on a recognised rate limit |
| Complete a stage | `/aiko-run` | `aiko_complete_stage` | Drag to the next column |
| Post the stage's outcome into the card's discussion | `/aiko-run` | `aiko_add_comment`, `aiko_list_comments` | Card page - discussion tab |
| Record and search memory | `/aiko-memory` | `aiko_store_memory`, `aiko_search_memory` | — (not in the UI yet; REST: `GET .../memory`, `GET .../memory/search?q=`, `GET`/`PUT`/`DELETE .../memory/document`) |
| Edit the pipeline | — | — | Workflow page |
| Read settings | — | `aiko_get_settings` | Settings page |
| Change settings | `/aiko-settings` | `aiko_update_settings` | Settings page; the installation launch mode is on the agents page |
| Rebuild projections | — | `aiko_reindex` | — (`aiko reindex`) |
| Diagnose the installation | `/aiko-doctor` | `aiko_doctor` | — (`aiko doctor`) |
| Verify a project's data | — | `aiko_verify_project` | — (`aiko verify`; `--seal` records the baseline, and only the user runs it) |
| Repair the installation | `/aiko-repair` | — | — (`aiko repair --fix`) |
| Update the installed Aiko | `/aiko-update` | — (`aiko update`, `aiko install --from`: resolve, verify, stage, replace, roll back, record; the installer is one caller of it) | — (`aiko update [--check]`) |
| Back up a project | `/aiko-backup` | `aiko_backup` | — |
| Link a project, say what it is for and where its reference lives | `/aiko-link <slug> <description>` | `aiko_link_project`, `aiko_unlink_project`, `aiko_list_links` | Rail - *Linked projects* |
| File a card into a linked project | `/aiko-link` for the link, then the project's own contract | `aiko_create_card_in_project` (`userConfirmed` on an *Ask* project) | — (only an agent files the card; it lands on the target project's board) |
| Start a card in a linked project | — (the contract names `aiko_start_linked_stage`) | `aiko_start_linked_stage` - the target project's launch mode applies, and a configured `agentInstanceId` may name the agent | — (the agent starts it; the target's card shows the run and its feed records the origin) |
| Decide whether a linked project may be written to | — | — (the `crossProject` section of the writing project's settings: its policy and its list of targets) | Project settings - *Writing to other projects* and *Projects this one may write to* |
| See where a cross-project card came from | — | — (the card carries its own `origin`) | Card page - *Origin*: the source project, the source card when one was named, the adapter and how long ago |
| Manage a run - start, pause, resume, hand off, complete, cancel | `/aiko-run`, `/aiko-handoff` | `aiko_start_stage`, `aiko_pause_execution`, `aiko_resume_execution`, `aiko_handoff_execution`, `aiko_complete_stage`, `aiko_report_agent_state` | Card page - *Start stage*, *Launch agent*, *Pause run*, *Resume run* and *Cancel run*, with the live log and the attempt history |
| See every active run of the project | — | — (the board snapshot carries the latest run of each stage) | — (runs are visible inside a card only; no project-wide section) |
| Read the project's event journal | — | — | — (`GET /api/v1/projects/{id}/events/history` exists; nothing reads it) |
| Move a card with explicit stage actions (next, return, cancel) | — | `aiko_move_card` | — (drag only; the explicit actions are not built) |
| Ask an agent to do something from the board | `/aiko-commands` | `aiko_list_commands`, `aiko_claim_command`, `aiko_finish_command` | Card page - *Command for an agent*: place one and see whether it is waiting or taken; the agent's report is in the *Runs* tab |
| Work every unfinished card of the board | `/aiko-run-all` | `aiko_list_board`, then the run tools per card | Board - *Work the board*: places the request and shows what became of it |
| Conduct a release of a version | `/aiko-release [scheme-id]` - the procedure names no order of its own: it reads the scheme that id names out of the project context and works its steps, and naming none is a question rather than a default | `aiko_list_releases`, `aiko_record_release` | Release screen - *Release*: the history, and a button that opens a dialog naming the policy and the agent before it places the command; a page per release lists the tasks that went into it; project settings - *Release schemes*: the orders this project holds |
| Show the access token | `/aiko-token` | `aiko_token` | — (`aiko token show`) |
| Manage agent integrations | `/aiko-agents` | — (`aiko agent list` / `install` / `uninstall`) | `/daemon` - discovery and bridges; `/agents` - launch mode and global instances, with transport and environment; `/p/{id}/agents` - effective instances, project overrides and *Return to global setting* |

An agent is detected by every signal it leaves behind, not only by an executable: a CLI is found on `PATH`,
while a desktop app or an IDE extension - which has nothing on `PATH` at all - is found by its own data
directory (`~/.claude`, `~/.codex`, `~/.cursor`, `~/.zcode`, `~/.cline`, `~/.config/opencode`). Detection decides what the dashboard
offers and what a repair touches; it never runs the agent, so no version is reported.

## What the installer writes

Per project (`aiko agent install --project <id>`). The contract and the procedures travel separately:

| Agent | Rule - the contract, read every run | Skills and commands - the procedures |
| :-- | :-- | :-- |
| Claude Code | `CLAUDE.md` block | `.claude/skills/aiko-*/SKILL.md`, `.claude/commands/aiko-*.md` |
| Codex | `AGENTS.md` block | `.agents/skills/aiko-*/SKILL.md` (no commands) |
| Cursor | `.cursor/rules/aiko.mdc` | — (neither skills nor commands) |
| ZCode | `AGENTS.md` block | `.zcode/skills/aiko-*/SKILL.md`, `.zcode/commands/aiko-*.md` |
| Cline | `.clinerules/aiko.md` | `.cline/skills/aiko-*/SKILL.md` (no commands) |
| OpenCode | `AGENTS.md` block | `.opencode/commands/aiko-*.md` |

One create procedure per card type the project defines is written alongside the rest, and both are a
projection of the workflows: they are re-written when a type is created or removed, and only for the agents
already connected to that project.

Codex, ZCode and OpenCode share the `AGENTS.md` block: it is the cross-client mechanism ZCode reads project
instructions from, and the content is identical, so two adapters merge into one block instead of fighting
over the file.

Globally, for every user (`aiko agent install --scope user`, which is what the installer runs). One
orientation skill explains the flow; the actions are commands:

| Agent | Files |
| :-- | :-- |
| Claude Code | `~/.claude/skills/aiko/SKILL.md`, `~/.claude/commands/aiko-*.md` |
| Codex | `~/.codex/skills/aiko/SKILL.md`, `~/.agents/skills/aiko/SKILL.md` |
| Cursor | `~/.cursor/rules/aiko.mdc` |
| ZCode | `~/.zcode/skills/aiko/SKILL.md`, `~/.zcode/commands/aiko-*.md` |
| Cline | `~/.cline/skills/aiko/SKILL.md`, `~/.agents/skills/aiko-*/SKILL.md` |
| OpenCode | `~/.config/opencode/opencode.json` (`aiko-<handle>` entry), `~/.config/opencode/commands/aiko-*.md` |

Cline gets its procedures globally as well as in the workspace, and the duplication is deliberate: a Cline
build that does not surface workspace skills - the desktop app reads the global root and leaves a project's
`.cline/skills` alone - would otherwise find no procedure at all. The generic ones are project-agnostic by
design, because each reads the project context at run time, so one global copy serves every project. A
procedure per card type stays in the workspace: a type is one project's data, and the type-agnostic
`aiko-create` covers it.

A user-scope procedure therefore starts by working out which project it is in, because it is visible in every
folder while the project is whichever folder the user has open. It runs
`aiko project find "<working directory>"`, which answers with the project - a folder inside one resolves to
it - or with one of the two ways there is none: a folder that carries `.aiko` but is not registered with the
daemon, and one that is not an Aiko project at all. In both cases the procedure reports the matching
`aiko init` command and stops, rather than acting on some other project. A workspace copy needs none of this:
it sits in the project, and the client that reads it is configured for that project.

Creating a project is the other half: the init command is generated per adapter and names that adapter, so
`aiko init <path> --agent <id>` registers the project and connects the agent in one step. The step is
idempotent - it writes only what is missing, and an agent already connected to the project is reported as such
instead of failing, which is what a second agent running init on the same project needs. A project created
from the dashboard's form takes the other road: the form offers the agents that are already connected for the
user, and the ones ticked there are connected to the new project in the same gesture.

Codex loads user-scope skills from its own root, `~/.codex/skills` (its built-ins live in
`~/.codex/skills/.system`), so the global skill is written there; the portable `~/.agents/skills` copy
is kept for layouts that read that tree. Set `AIKO_USER_HOME` to install into a different home
directory.

Cline keeps MCP servers **globally only** - a workspace carries skills and rules, not a server - so a
project install adds one entry named after the project's own handle (`aiko-<handle>`) to both files Cline
reads: `~/.cline/data/settings/cline_mcp_settings.json` (desktop app and IDE extension) and
`~/.cline/mcp.json` (CLI). Several projects can be connected at once; Cline enables and disables
servers per session. Its entry spells out `"type": "streamableHttp"`, because Cline falls back to the
legacy SSE transport when the type is missing. Cline receives the project procedures as skills - it has no
commands - and they are named after the procedures (`aiko-create`, `aiko-run`, ...) rather than `aiko`,
which is the name the global skill holds and Cline resolves first. That precedence is why the workspace
skill used to be called `aiko-project`. The contract itself sits in `.clinerules/aiko.md`, which Cline
reads on every run.

OpenCode reads its MCP servers from a flat `mcp` object rather than a `servers` list, so its entry carries the
client's own `"type": "remote"` tag beside the `url` and the `headers`. The workspace file is `opencode.json` at
the project root and the global one is `~/.config/opencode/opencode.json`, where each project is added under its
own key (`aiko-<handle>`) for the same reason Cline needs one: a global file cannot name a project. The
procedures reach it as commands in `.opencode/commands` (workspace) and `~/.config/opencode/commands` (global),
and the contract sits in the `AGENTS.md` block rather than the file's own `instructions` array - one file has one
writer, and a second Aiko entry in the same JSON would fight the MCP one.

Installation is idempotent and preserves your own settings; uninstall removes only Aiko-managed
content (MCP entries, managed blocks, and files carrying the Aiko ownership marker).

## Direct command delivery

A command placed on a card is written to `.aiko/commands.json` first; direct delivery is a transport over that
record, not a second source of truth.

### Adapter and instance

An **adapter** is a program Aiko knows how to connect to (Claude Code, Codex, Cursor, ZCode, Cline, OpenCode):
its installation, its MCP entry, its skills and commands, and its default configuration. An **agent instance**
is a named configuration that runs one adapter - `claude-code`, and any number of additional ones such as
`claude-code-deepseek` or `claude-code-work`. The instance carries the transport, the environment, the
capabilities, the priority and the session limit; the installation stays shared with its adapter. A command, a
delivery record and a stage attempt all name the instance, so two configurations of one adapter keep their own
history.

Each instance has two layers: `%LOCALAPPDATA%\Aiko\agents\<instanceId>.json` for the machine and
`.aiko/agents/<instanceId>.json` for the project. The effective document names the transport (`command`, `acp`
or `sdk`) and what the agent can do: how it reaches Aiko (`mcp`, `rest`, `cli`), which actions and stages it
accepts, which card types, its permission modes and how many sessions it may run. The default instance of an
adapter has the adapter's own id (`claude-code`), so a configuration file written before instances existed -
`<adapterId>.json` without an `adapterId` - is read as that default instance; nothing has to be migrated.

```json
{
  "schemaVersion": 1,
  "id": "claude-code-deepseek",
  "adapterId": "claude-code",
  "displayName": "Claude Code (DeepSeek)",
  "transport": "acp",
  "acp": {
    "mode": "npx",
    "executable": "npx",
    "args": ["-y", "@zed-industries/claude-code-acp"],
    "environment": {
      "ANTHROPIC_BASE_URL": "https://api.deepseek.com/anthropic",
      "ANTHROPIC_AUTH_TOKEN": "...",
      "ANTHROPIC_MODEL": "deepseek-chat"
    },
    "secretKeys": ["ANTHROPIC_AUTH_TOKEN"]
  }
}
```

`environment` of `acp` (and of `sdk`) is added to the agent process on top of its own environment. Values are
merged by key across the layers - adapter default, user, project - and the sentinel `***` in a higher layer
means "inherit the lower one".

### Secrets and public variables

Environment values are split into public variables and secrets. The API returns a saved secret as `***`.
The editor hides secret values while you type. Keep the field unchanged to retain a saved value, or
replace it to update the secret. Public variables, such as a base URL or model name, remain visible.
Secret keys are named in `secretKeys`; a configuration that states no list is classified by its
key names: a key containing `TOKEN`, `SECRET`, `PASSWORD`, `CREDENTIAL` or `AUTH`, or ending in `_KEY`, is a
secret; everything else is a variable. The settings screen groups the rows into Variables and Secrets and lets
a row move between them. The config file is the only place a real secret lives, and a `PUT` that sends `***`
back keeps the stored value, while a key left out is removed. A public key sent as `***` is stored literally,
so reclassifying a secret as a variable never publishes it. Aiko does not write environment values into logs,
delivery records or error text.

A row with a value needs a name. Names must be unique across variables and secrets. Leading and trailing
spaces are ignored, and names that differ only in case count as the same.

### Transports

- `command` - the agent takes the command from the queue, exactly as before. This is always available and is
  the fallback.
- `acp` - Aiko starts the agent over the Agent Client Protocol. It opens a session, passes Aiko's MCP endpoint
  and a short-lived scoped token, sends the stage instruction, streams the agent's updates and cancels the
  session if the command is withdrawn. Claude Code has two launches. **Native** is the Capastrum Claude
  Code action: Aiko starts the `claude` CLI directly, with no ACP client and no bridge executable, and
  hands it the prompt, workspace, environment and Aiko MCP server. **npx** starts the external adapter
  `@zed-industries/claude-code-acp` over ACP; DeepSeek Harness exposes an ACP profile. The instance's
  environment reaches the launched process, which is how the same Claude Code runs against a different
  endpoint or model. A configuration saved with a custom command keeps running over ACP, but the editor
  offers only Npx and Native. Permission requests are decided by Aiko: work inside the project root is
  allowed, a path that leaves it is denied. The editor checks the `claude` CLI when Native is chosen and
  shows whether it was found.
- `sdk` - the same delivery through a registered SDK adapter. No adapter ships yet: Claude Agent SDK and dsh
  SDK are not .NET packages, so ACP is the supported path for both. The contract is ready for the first
  adapter.

The card's command picker offers the project's configured instances by their display names, and the route
preview asks the daemon about that instance before the command is placed. `aiko_start_stage` accepts an optional
`agentInstanceId` beside the adapter id, and the attempt it records carries both; a record written before
instances existed reads as its adapter id, which is the default instance.

If the agent does not support the transport, cannot reach Aiko, is busy, or the session fails, the command
stays in the queue. A command that named an instance is never silently given to another one. On restart, open
sessions are marked lost and the command stays taken; Aiko does not retry automatically, so the same stage is
not worked twice.

Current limits: permission decisions confine work to the workspace root - the card's declared scope is not
parsed exactly; the agent settings screen edits the display name, the transport, the launch (Native or
npx; a saved custom command stays visible until it is changed), the npm package or command arguments and
the environment, while timeouts and SDK settings stay read-only; Aiko does not push and never commits on
its own; a command-only agent is never started by Aiko and stays in the queue.

### Agent screens

The UI splits the agent screens the way the daemon does: the MCP bridges stay with the daemon, and the
launch mode and the launchable instances live on their own screen.

- `/daemon` is the installation's daemon and bridge screen: the running daemon and the MCP bridges Aiko
  writes into each agent's own configuration.
- `/agents` is the installation's agent screen: the launch mode every project and stage inherits when they
  state none, and the global (user-level) instances from `%LOCALAPPDATA%\Aiko\agents\`. The instances are a
  compact list; choosing one opens its editor. Removing the user layer of a default instance returns it to
  the adapter's own defaults; removing a named instance deletes it.
- `/p/{id}/agents` is the project's screen: the effective instances - adapter defaults, installation
  instances and project overrides - each value marked with the layer it came from. Saving an instance with
  the same id writes `.aiko/agents/<id>.json` and overrides the installation layer; *Return to global
  setting* deletes that project layer with `DELETE /api/v1/projects/{id}/agent-configs/{id}`, so the
  installation or adapter configuration applies again. The user layer has its own
  `DELETE /api/v1/agent-configs/{id}`.

The rail leads to both agent screens; neither the daemon nor the agents screen adds a second link to the
other. The project and stage launch modes stay in project settings and the workflow editor, where they can
inherit the installation level.

### Launching a stage

Aiko starts the agent itself when the launch mode says so. The mode resolves from the stage to the
project and then to the installation-level document (`%LOCALAPPDATA%\Aiko\app-settings.json`, which holds
only `launch`); silence is `manual`. `manualConfirm` records the run and waits for *Launch agent*, and
`automatic` starts the chosen instance at once. Starting a stage on the card picks the instance; the run
panel shows the live log and the attempts, and pause, resume and cancel reach the process. A repeated
start of the same running stage returns the same execution.

An automatic run that hits a confidently recognised rate limit hands the execution to the next enabled
instance the stage allows - instance by instance, so a second configuration of the same adapter is
eligible - and the prompt tells it to continue from the card. With no next instance the run becomes needs
attention. A daemon restart does the same for runs its journal still calls `Running`. The process writes to
the execution log (`GET .../executions/{id}/log`, event `execution.log`), and its text appears on the card
as it arrives.

The workspace follows the project's `workspaceMode`: `shared` is the checkout you have open, and `worktree`
gives each execution its own detached Git worktree under
`%LOCALAPPDATA%\Aiko\worktrees\<projectId>\<executionId>`; a hand-off keeps it.

### Starting work in a linked project

An agent that filed a card into a linked project can start it there with `aiko_start_linked_stage`. The
current project must link to the target, and its `crossProject` policy decides: `deny` refuses, `ask`
needs `userConfirmed=true`, `allow` starts; a non-empty target list narrows the reachable projects. The
target card's stage and blockers are checked as a local start, the agent is chosen by `agentInstanceId`,
then `agentAdapterId`, then the stage's default adapter, then the first enabled instance, and the stage
must allow it. The target project's launch mode decides what actually happens - record, wait for
confirmation or start - so an automatic target can start its own agent without the caller holding
anything but the link. The target's feed receives a note with the source project, the source card and the
adapter that asked; the scoped token of the calling project does not reach the neighbour by itself.

## Rate limits and handoffs

When an agent reports `rate-limited`, hand the execution to another agent with
`aiko_handoff_execution`. An automatic run does the same by itself when the rate limit is recognised
confidently and a next instance exists. The full attempt history is preserved either way.
