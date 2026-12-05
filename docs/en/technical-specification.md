# Aiko: Technical Specification and Architecture

> [Русская версия ->](../ru/technical-specification.md) - [Requirements journal](requirements-discussion.md) - [README](../../README.md)

---

Version: 0.1
Status: approved MVP foundation
Date: 2026-09-14

## 1. Purpose

Aiko (AI kanban orchestrator) is a local development orchestrator and a guided Kanban
pipeline for collaboration between a user and several AI agents. The system ties requirements,
tasks, documents, performers, history and actual file changes into a single traceable process.

Aiko does not replace Claude Code, Codex, Cursor or ZCode. It provides them with shared context,
workflow, memory and a stable MCP contract.

Projects use the `.aiko` directory, and builds and MCP tools carry the Aiko name. A previously
saved port remains valid until explicitly changed in the installer; for a fresh installation the
preferred port is `24560`.

## 2. Goals

- One global daemon serves several local projects.
- StoryCards and TaskCards form a typed graph.
- Every card has a folder with Markdown artifacts and structured metadata.
- The user creates and changes workflows without recompiling the application.
- A workflow stage can run in a selected AI agent.
- Different stages of one card can be executed by different agents.
- An unfinished stage can be handed to another agent without losing context.
- Several agents can work in parallel with explicitly shown risks of the shared checkout.
- The PWA provides the Kanban board, history, settings and artifact viewing.
- The system stays local, portable and requires no external database.
- A new agent is integrated by an adapter, not by changing the domain core.

## 3. Out of MVP scope

- A cloud Aiko server.
- Multi-user collaboration over the network.
- Automatic Git branch merging and conflict resolution.
- A mandatory vector database and embeddings.
- Cross-project card relations.
- A single cross-project Kanban board.
- A hard sandbox over `ScopeFiles`.
- Guaranteed forcing of any model to call an MCP tool.
- A full worktree isolation implementation, if it delays the first working release.

## 4. Terms

- **Project** - a registered local project root.
- **Card** - the common entity of a StoryCard or TaskCard.
- **StoryCard** - a large need or user story.
- **TaskCard** - atomic or composite technical work.
- **Workflow** - a configurable set of statuses and transitions for a card kind.
- **Stage** - a workflow status/stage with its associated instruction.
- **StageExecution** - one resumable execution of a card stage.
- **AgentAttempt** - an attempt of a specific agent to complete a StageExecution.
- **Artifact** - a document or other file expected or produced at a stage.
- **DeclaredScope** - the initially declared list of files/globs.
- **ActualFiles** - the actually changed files.
- **Projection** - a saved view over the single card set.
- **Durable memory** - verified project knowledge useful across sessions.

## 5. System context

```text
+----------------------------------------------------------+
|                    Aiko daemon                     |
|  REST + SSE  |  MCP Streamable HTTP  |  stdio proxy API |
|  scheduler   |  workflow engine      |  memory service  |
|  SQLite      |  project filesystem   |  agent adapters  |
+------+--------------+---------------+--------------+------+
       |              |               |              |
 Local PWA       Claude Code        Codex       Cursor/ZCode
```

The daemon starts once per user and listens on loopback only by default.

## 6. Solution components

### 6.1 Domain

Contains cards, relations, workflows, priority computation, executions, attempts, scope and
policies. Depends on no transport, file system, SQLite or specific agent.

### 6.2 Application

Contains use cases and ports:

- project registration and discovery;
- card and relation CRUD;
- stage transitions;
- start, pause, handoff and completion;
- projection computation;
- memory management;
- adapter installation planning.

### 6.3 Infrastructure

Implements:

- the global SQLite database;
- reading and atomic writing of `.aiko`;
- FileSystemWatcher and reconciliation;
- agent process launching;
- Git inspection;
- the official adapter set;
- log storage and rotation.

### 6.4 Server

A single ASP.NET Core .NET 11 process:

- REST API `/api/v1`;
- event SSE `/api/v1/events`;
- MCP endpoint `/mcp/projects/{projectHandle}` - the project's readable handle;
- health/readiness endpoints;
- serving the local PWA;
- the background run scheduler.

### 6.5 Web

A Blazor WebAssembly PWA on Flare.Blazor:

- project selection;
- Kanban projections;
- cards, graph and artifacts;
- executions and live logs;
- workflow, agent, security and Git settings;
- the initialization wizard.

The interface language follows the browser: the UI culture is resolved from the browser's language
preferences at startup, and the neutral resources are English, so a language Aiko does not translate
falls back to English rather than to another translation.

## 7. Storage

### 7.1 Separation of responsibilities

`.aiko` is the local, human-readable source of project data. The global SQLite database is a fast
index and the source of runtime state.

By default the installer adds `/.aiko/` to `.gitignore`. The user can choose another policy.

### 7.2 Project layout

```text
.aiko/
  project.json
  workflows/
    story.json               # a workflow definition: one .json file per type
    task.json
    Stories/<STORY-ID>/      # the cards of that type: one directory per card
      card.json
      request.md
      analysis.md
      implementation.md
      handoffs/
    Tasks/<TASK-ID>/
      card.json
      request.md
      analysis.md
      architecture.md
      implementation.md
      artifacts/
      handoffs/
  projections/
    tasks.json
    stories.json
    combined.json
  memory/
    index.md
    architecture.md
    conventions.md
    lessons.md
  commands.json            # the queue of commands a screen placed for an agent
  manifest.json            # checksums of a sealed baseline, for `aiko verify`
  runtime/                 # always local, never committed
```

The presence of a specific Markdown file is defined by stage requirements, not by a fixed set: `aiko init`
creates `workflows/`, `projections/`, `memory/` and `runtime/`. A card lives in the collection of its type,
`workflows/<collection>/<cardId>/` - `workflows/Tasks/TASK-1/` - and that directory appears with the first
card of the type, while `handoffs/` appears with the first hand-off of a stage to another agent. The
collection is named after the workflow that defines the type - the workflow's own name in the project
settings, so the type `task` is filed under `Tasks` - and the name is made fit to be a directory. A project
created before this rule keeps the name it was given, the plural of the type id (`tasks`), and both names
are read, so nothing has to be migrated. What tells the two kinds of entry under `workflows/` apart is their
shape rather than a list of names: a `.json` **file** is a workflow definition, a **directory** is the
collection of that type's cards. A project may therefore name a type anything at all, including after a
service directory. Cards of a project made before they were filed this way are moved under `workflows/` when
the daemon starts, or by `aiko repair --fix`; until then they are read where they are. `commands.json`
appears with the first command a screen places for an agent (see 12.2). `manifest.json` appears only when
someone seals a baseline with `aiko verify --seal`: it records the checksum of every file above except
`projections/` and `runtime/`, which are service state rather than project data, and it is what `aiko verify`
compares the tree against (see 23).

### 7.3 Global SQLite

Recommended Windows path: `%LOCALAPPDATA%/Aiko/aiko.db`. On Linux/macOS the standard platform
user-data directory is used.

Main tables of the implemented schema (`AikoDatabase`):

- `schema_migrations` - applied schema versions;
- `projects` - the catalog of registered projects;
- `cards` - the card projection;
- `relations` - the relation projection;
- `executions` - stage runs, with their agent attempts, as one document;
- `events` - the event journal behind SSE (watermark and replay);
- `memory_fts` - the FTS5 memory index.

Workflows, Kanban projections and card content live in the `.aiko` files; SQLite holds only the index and
the runtime state. There are no separate tables for `Workflows`/`Stages`, `AgentInstallations`,
`CardLeases`, `Workspaces`, `Logs`, `BrowserSessions`, `Permissions`, `MemoryEntries`/`MemoryEdges` or
`CardSearch`: leases and agent installations are not stored, and full-text search goes through
`memory_fts`. The per-section status is in §29.

SQLite uses WAL, transactions, foreign keys (projections cascade when a project is removed) and indexes
over Project, Card and timestamps. FTS is used for memory full-text search. The relation graph is walked
in memory over the `relations` projection, not with a recursive CTE.

### 7.4 Synchronization

- The daemon is the only regular writer of structured data.
- `card.json` carries a `revision`.
- Writes go through a temporary file and atomic replace.
- The SQLite projection is rebuilt from `.aiko` by `aiko reindex` (or
  `POST /api/v1/projects/{projectId}/reindex`).
- The daemon rebuilds every project's projection when it starts, so edits made while it was away (a git
  pull, a checkout) are on the board from the first request. A save refused because the card's file moved
  on brings that card's projection up to the file and publishes `card.updated`, so the retry names the
  revision that is there. Once a card's file is written, its projection and event follow without the
  request's cancellation token.
- Reacting to external JSON edits immediately (FileSystemWatcher as a signal plus optimistic
  reconciliation) is not implemented: between starts the projection is refreshed by those conflicts and by
  `reindex`. That is post-MVP (see §29).

## 8. Card model

Common Card fields:

- `id`, unique within the project;
- `projectId`;
- `kind`: the card type id, which is the workflow id capitalised (`Story`, `Task`, or any type the project declares);
- `title`, `summary`;
- `workflowId`, `stageId`;
- `revision`;
- `tags`;
- `scores` and the computed priority snapshot;
- `declaredScopeFiles`;
- `actualChangedFiles`;
- `artifacts`;
- timestamps;
- the current performer and per-stage performer settings;
- custom metadata extensions.

StoryCards and TaskCards have their own configurable workflows. This replaces the original
constraint where a Story was static.

## 9. Relation graph

A relation is stored once as a directed edge. The reverse view is computed.

Built-in types:

- `implements`: a Task implements a Story;
- `parent-child`: card decomposition;
- `blocks`: one card blocks another;
- `relates-to`: a symmetric semantic link.

Built-in types may affect the scheduler and priority. Custom types are allowed as an extensible
catalog but by default carry only visual/search semantics.

In the MVP both endpoints of a relation belong to one project. `blocks` cycles are forbidden.
`relates-to` cycles are allowed. Reverse links are not duplicated in storage.

Cross-project **writes** are a separate decision and are allowed for three operations: creating a card in a
linked project, leaving a note in its discussion, and updating its card (requirements, request while it is
still in `backlog`, title, priority, size and scope). All three follow the sending project's policy (`deny`,
`ask` or `allow`, plus an optional list of allowed targets) and use the same `userConfirmed` confirmation on
`ask`. A created card records its origin (`originProjectId`, and `originCardId` when a source card was named);
a cross-project note and the requirements-change note carry their origin too. The target project configures
nothing here and only reads it. Estimation, stage moves, run start/completion, archiving, taking a card and
commit reports stay project-scoped. Cross-project relations and a shared cross-project board stay out of the
MVP.

## 10. Priority

Every card has its own scoring criteria. A criterion defines an id, title, range, weight and an
`aiInstruction`. Size has a configurable factor.

The base card score:

```text
OwnScore = Sum(Wcriterion x NormalizedCriterionValue) x SizeFactor
```

For a Task with parents:

```text
EffectivePriority =
  (Wtask x OwnScore + Wparent x Max(ParentEffectivePriority))
  / (Wtask + Wparent)
```

Defaults: `Wtask=0.7`, `Wparent=0.3`. Without parents `OwnScore` is used. `relates-to` does not
affect priority. The formula and factors are versioned; the saved snapshot contains the formula
version.

## 11. Workflows and internal skills

A Stage contains:

- a stable ASCII id and a display title;
- order;
- allowed card kinds;
- the execution instruction;
- the default agent;
- allowed agents;
- expected output artifacts;
- the reaction to each missing artifact;
- action policies;
- verification commands;
- auto-advance rules.

The user can create a Stage and write an instruction. Aiko turns it into an internal skill.
The MCP tool list stays stable; the dynamic instruction is returned through the stage context.

Every stage instruction Aiko ships carries one rule: the agent acts only on what it understands. The base
template states the rule in every stage and states it in full in the analysis and implementation stages -
when the task, its scope or an approach is unclear or would conflict with the architecture, compatibility or
the project's conventions, the agent stops and asks the user, offers the alternatives with their tradeoffs,
and does not carry out a weak instruction silently. The project context repeats the rule, so a project whose
workflows predate the template reads it too.

Two stage ids are **reserved**, and the engine enforces both rather than trusting the document: a pipeline
begins with `backlog` and ends with `done`. `WorkflowDefinition.BacklogStageId` / `IsBacklog` and
`WorkflowDefinition.DoneStageId` / `IsDone` state them, `WorkflowDefinition.IsLastStage` reads the end of a
pipeline from the reserved id rather than from the stage with the greatest order, and
`WorkflowDefinition.RefuseReservedStages` states the rule once for every caller. A workflow that breaks it is
refused when it is written (`FileProjectDefinitionStore.ValidateWorkflow`, and `WorkflowEndpoints.Validate` for
both projects and templates) and refused when it is read, with the file named; a project that predates the rule is
brought to it by `WorkflowStageMigrator` at daemon startup, in `aiko repair --fix` and on update, and whatever
that cannot repair - a pipeline with no `backlog` stage, whose first stage is the author's decision - is named by
`aiko doctor` under `workflow-stages`. The workflow editor mirrors the rule: neither reserved column can be
removed or reordered away. The point of it is that "finished" is one fact: `CardCompletion.IsFinished` is true
only in the `done` stage, so the work queue, the archive gate and the blocking rule all agree about a card that
ends somewhere else - namely that it has not ended.

Skills come in two scopes. **Global** (user-scope) skills manage Aiko itself and work before or outside any
project; **project** skills are written by `/aiko-init` and belong to one project. The mapping
"skill -> MCP tool -> UI path" is kept in `agent-integration.md`, so a capability reachable from an agent
can be compared against the interface.

Base skills are built from `SkillsExample` but drop the binding to a specific database, project
and the old `.claude/workflow` structure.

A missing artifact is handled by the `allow`, `warn`, `retry`, `needs-attention` or
`block-auto-advance` policy. The user can always move or cancel a card manually; the override is
recorded in history.

## 12. Execution and handoff

A `StageExecution` belongs to a card and a stage. The workspace belongs to the StageExecution,
not to the agent. An `AgentAttempt` describes an individual performer.

Attempt states:

- `queued`, `running`, `waiting-for-user`, `rate-limited`, `paused`, `failed`, `cancelled`,
  `superseded`, `completed`.

Handing off to another agent creates a new Attempt inside the same StageExecution. A handoff
includes:

- the card and the stage skill;
- decisions and the progress summary;
- completed and remaining steps;
- declared/actual/out-of-scope files;
- artifacts;
- workspace and diff;
- the last useful error/output;
- a reference to the previous Attempt.

### 12.0 Agent launch and automatic handoff

A stage can be started by an agent or by Aiko itself. The **launch mode** resolves stage → project → user
installation, and silence is `manual`:

- `manual` records the execution and starts nothing;
- `manualConfirm` records it in `WaitingForUser`; `POST .../executions/{id}/launch` (the card's *Launch
  agent*) starts the process;
- `automatic` starts the process as soon as the execution is recorded.

`IExecutionLaunchService` resolves the mode and the agent, and `IAgentProcessRunner` starts it. A native
Claude Code instance runs through Capastrum's `ClaudeCodeRunner` - no ACP client and no bridge executable -
while the npm adapter and a configuration saved as a command start a process through `Capastrum.Acp`. Both
receive the execution's workspace, a scoped MCP endpoint and the instance's environment. `AgentLaunchRegistry`
allows one process per execution; a repeated start of a stage that is already running returns that execution
instead of starting a second process. The process's text goes into the execution log, permission requests
are decided by `AgentPermissionPolicy` inside the workspace root, and the result is classified as
`Completed`, `Failed`, `RateLimited` or `Cancelled`. Handing a stage to another agent keeps the same
execution and workspace and appends an attempt.

The fallback is automatic only on a confidently recognized `rate-limited`: the next enabled instance the
stage allows and that has not been attempted takes the same execution, and its prompt says to continue from
the card's artifacts and feed. The instance is the unit, so another instance of the same adapter is a valid
next agent. No candidate leaves the run in `NeedsAttention`. A daemon restart marks journal entries still
in `Running` as `NeedsAttention` (`ExecutionRecoveryService`), because the daemon has lost the process it
started; resuming starts a new attempt.

The `command` transport keeps the queue: Aiko does not start a command-only agent, and its delivery is the
queue record described in §12.2.

### 12.1 Stage state and the completion gate

A stage has no stored status: its state is derived from the card's `StageExecution` rows, so the run journal is
the single source of truth. Five states are shown on the card page and the board:

| State | Derived from |
| :-- | :-- |
| pending | no run for the card's current stage |
| running | the stage's latest run is `Running` |
| waiting for a decision | the latest run is `WaitingForUser` |
| paused | the latest run is `Paused`, or `NeedsAttention` (an agent failure or a rate limit) |
| completed | the latest run is `Completed` |

A forward move (`aiko_move_card`) and the start of another stage (`aiko_start_stage`) are refused while the
current stage has no `Completed` run; starting the current stage again continues that run instead of creating a
second one. That is **one run is one stage**: the `/aiko-run` procedure performs one stage and stops, and
`/aiko-run <cardId> --all` is the explicit exception that walks the pipeline and descends into the card's
children - creating the ones a container's stage calls for and working each child before returning to its
parent, with the parent's run parked so the tree keeps one run slot - and still stops on a question to the user,
a failure or a rate limit, a forbidden policy or a missing required artifact. The board's REST move
endpoint is deliberately not held to the rule: the board is how a person corrects their own board, and
`aiko doctor` reports the cards that were pushed past an unfinished stage.

A card can also leave the board without leaving the project. Being in the archive is a **mark in the card's own
metadata** - `Card.Metadata["archivedAt"]`, read back through `Card.ArchivedAt`, with `Card.IsArchived` asking
whether the key is there rather than whether its text can be read - and not a stage and not a folder: the files,
the feed, the runs, the artifacts and the relations stay exactly where they were, which is what makes the archive
reversible. `CardCompletion.IsFinished` states the one condition - the card sits in the reserved `done` stage of
its own workflow and that stage's latest run is `Completed` - and the work queue and the archive gate both read
it, so "finished" has one definition rather than two. `CardArchiving.Refuse` gates putting a card away (already
there, an open run, not finished) and `CardArchiving.RefuseWork` refuses starting a stage on, or moving, a card
that is in the archive. The board snapshot carries the archive beside its cards (`ArchivedCards`, null from an
older daemon reading as an empty archive), the work queue and both metric groupings leave archivable cards out,
and `aiko_list_cards` leaves them out unless `includeArchived` is true. Nothing is hidden from a reader, though:
`aiko_get_card`, `aiko_get_card_artifact` and `aiko_list_comments` answer for a card in the archive exactly as
they always did.

`aiko_complete_stage` requires the card to carry an estimate made during that run: the moment of the last
criterion write (`Card.Metadata["estimatedAt"]`) must be at or after `StageExecution.CreatedAt`, or the call is
refused with the tool and the readiness criterion to use. A project that defines no criteria has nothing to
estimate and completes without the check; a caller with no settings service is not gated either. In the
default template the rule is carried by the stage instructions themselves ("before completing the stage,
re-estimate the card with `aiko_estimate_card`"), and the working contract states it in `aiko_get_project_context`.

### 12.2 The command queue

Aiko can start an ACP agent itself (§12.0), so a request that starts in the UI does not have to wait for
an agent. A `command` agent is still one Aiko cannot start, and the project's command queue is what
carries the request until an agent takes it: `.aiko/commands.json`, one document per project, written
atomically beside the cards and readable without the daemon.

```text
{
  "schemaVersion": 1,
  "nextSequence": 3,
  "entries": [
    {
      "id": "CMD-1",
      "cardId": "TASK-70",
      "action": "Start",
      "stageId": "implementation",
      "executionId": null,
      "agentAdapterId": "cline",
      "text": null,
      "state": "Queued",
      "requestedBy": "you",
      "createdAtUtc": "2026-09-19T21:00:00+00:00",
      "claimedAtUtc": null,
      "finishedAtUtc": null,
      "message": null
    }
  ]
}
```

A file rather than a SQLite row: the global database is a rebuildable projection, and a command is
something a person typed that must not disappear with it. `nextSequence` is stored rather than derived so
an identifier is never reused after a command is removed.

Six actions. Four map onto an operation an agent already has: `Start` (`aiko_start_stage`), `Pause`
(`aiko_pause_execution`), `Resume` (`aiko_resume_execution`) and `Answer` (a note through
`aiko_add_comment`, then `aiko_resume_execution`, so the answer reaches the run that is waiting for it).
`Start` needs `stageId`; the other three need `executionId`, and `Pause` and `Answer` need `text` - a
command that names nothing an agent could act on is refused when it is placed, not queued as a trap.

The fifth is `RunBoard`, the one action that names no card: it asks an agent to work the whole board, and
the `/aiko-run-all` procedure is what carries it out. It is one command rather than one per card because a
pass stops on the first failure or forbidden action, and a queue of per-card commands would keep going
after that stop - the stop has to be one decision, so the request has to be one record. For the same reason
a project refuses a second open `RunBoard` while one is unfinished: two passes would take the cards in the
same order and interleave, and neither stop would mean anything. `cardId` is therefore nullable on a
command, and a board pass that named a card, a stage or an execution is refused rather than having the
field quietly ignored.

The sixth is `Release`, the second action that names no card: it asks an agent to conduct a release of the
project, and the `/aiko-release` procedure is what carries it out. The command's `text` names the release
policy - the id of the scheme the release follows - which the procedure reads to know which order to work
by; naming none is a valid request whose procedure lists the schemes it found and asks. A command a person
typed as `/aiko-release git-release` and one the release screen placed carry the same id in the same field,
so the procedure reads one input either way. Like the board pass it is one record rather than one per stage,
and a second open `Release` is refused: two releases at once would be two tags for one tree. The screen
itself shows the project's release history and places the command through a dialog that names the policy and
the agent; the probe route `GET /api/v1/projects/{projectId}/release` - the daemon's own version, the last
release found through the repository's `releases/latest` redirect, and the commit the project's tree is on -
still exists, but the screen no longer reads it.

The release itself is project data in three places, and each answers a different question:

- **How a release is conducted** is a *release scheme*: a named instruction to an agent, with a description
  and a body - the order of steps. Schemes live in the `release` section of the project's settings, and a
  project **holds** them rather than choosing one: which of them a release follows is named where that
  release is asked for, so nothing resolves to a single "scheme in force". The section still has levels - the
  project's own list wins over the template's, and the shipped one answers for a project that states
  nothing - and both shipped schemes travel with the project context, whole, so a procedure can read the one
  a request names. Two schemes ship with Aiko: `git-release`, an ordinary release whose tag carries the
  version and which becomes the latest one, and `git-pre-release`, the same order with a tag carrying `-pre`
  that does not become the latest one. `SafeDefault` carries both, so they are there in every project,
  including the ones created before schemes existed. The `/aiko-release` procedure names no order of its own:
  it reads the scheme the request names out of that list, works its steps, and asks when nothing is named.
- **What was released** is a record: `.aiko/releases.json`, a document of the project rather than a
  projection of the database, holding the version tag, the scheme the release followed, when it was
  recorded, a note, and the cards that went into it - newest first. The card list is *explicit*: a card is in
  a release because it was named when the release was recorded, not because of the state it happened to be
  in that day. A card that enters a release by date starts lying at the first move, and "which release did
  this task go into" stops having one answer. One version keeps one record: recording it twice is refused
  rather than overwritten, and a record nobody can read is refused rather than read as an empty history.
- **How the tag is read** is the workflow's business. GitHub does not infer "preliminary" from a tag's name,
  so `release.yml` recognises the `-pre` suffix itself and publishes such a release as a preliminary one that
  never becomes the latest - without that, a preliminary release would take the place of the ordinary one for
  everybody who installs without naming a version.

States: `Queued → Taken → Completed | Failed`, and `Queued → Cancelled`. Every transition is checked in
one place, under a per-project lock, which is what keeps two agents from carrying out one command twice;
a command placed for a named agent is left for that agent. Only a command nobody has taken can be
cancelled - one an agent holds is closed by that agent, because a screen cannot know whether the work it
asked for has happened.

The queue obeys no gate of its own: `Start` does not check the blocking graph, the concurrency limit or
the completion gate, because those belong to the execution the agent then starts. A refusal there reaches
the person as the command's `failed` message.

| Surface | Path |
| :-- | :-- |
| REST | `GET/POST /api/v1/projects/{projectId}/commands`, and `POST .../commands/{commandId}/claim`, `.../complete`, `.../fail`, `.../cancel` |
| MCP | `aiko_list_commands`, `aiko_claim_command`, `aiko_finish_command`, and `aiko_list_board` for the order the pass walks |
| CLI | `aiko commands [--project <id>] [--card <id>] [--state <open\|all\|state>]` |
| Agent procedure | `aiko-commands` - reads the queue, takes one command, carries it out, closes it; `aiko-run-all` - works the board, which is what a `RunBoard` command asks for |
| UI | Card page - *Command for an agent*: place one, and see whether it is waiting or taken; the outcome the agent reported is in the *Runs* tab. Board - *Work the board*: places a `RunBoard` command and shows what became of it. Release screen - *Release*: the version of the daemon that is running, the last release and the state of the tree, and a button that places a `Release` command; project settings - *How a release is conducted*: the order in words, and what installing the archive touches and what it leaves alone |
| Event | `commands.updated`, published on every change |

| Surface | Path |
| :-- | :-- |
| REST | `GET .../releases` (the history, newest first, each line with its card count), `GET .../releases/{version}` (one record with its cards and the current title of each card that can still be found), `GET .../cards/{cardId}/release` (the release that named the card, or 404) |
| MCP | `aiko_list_releases` (the history - the previous release is what tells the agent which cards have shipped since) and `aiko_record_release(version, schemeId, cards, notes)` (the one writer of the document) |
| UI | Release screen - the history, newest first, with each release marked ordinary or preliminary by its tag's suffix; a page per release at `/p/{handle}/release/{version}`, listing the tasks that went into it; a task's card says which release it went into, and says nothing when no release named it |
| Event | `releases.updated`, published when a release is recorded |

A release plan is the planned half of that same history: what a version is waiting for, rather than what it
shipped.

| Surface | Path |
| :-- | :-- |
| Storage | `.aiko/release-plan.json` — one plan per version: the tag, the scheme, the composition (card, when it joined, note, which released plan it was carried from), the "current" mark, when it was created, when the version was released and a note. A document of the project rather than a projection of the database: it holds the answer to "what was v0.2.0 waiting for", which nothing else knows |
| Rules | `ReleasePlans` — a plan's version answers to the release rule (it is the same tag), a project holds at most one current plan, and the plan of a released version is closed and no longer changes |
| MCP | `aiko_list_release_plans` — the plans with each card's readiness (finished, blocked, in work, missing) and who holds it; `aiko_update_release_plan(version, schemeId, addCards, removeCards, isCurrent, notes)` — the mutation of a plan that is still ahead; `aiko_delete_release_plan(version, carryIntoVersion)` — remove the plan of a version that will not be released; its cards are kept and may be carried into another plan; `aiko_close_release_plan(version, cardsToCarry, carryIntoVersion)` — close a recorded version's plan and carry the work that outlived it forward. Readiness is not stored: it is read from the live cards by the same rules the work queue uses |
| CLI | `aiko release-plan delete --project <id> --version <v> [--carry-into <v>]` — remove an unshipped version's plan; its cards are kept, and `--carry-into` moves them into another plan |
| Inflow | A card created while a plan is current joins it: `aiko_create_card` and the card form on the screen both call one service, so the two cannot disagree. Leaving a card out needs a reason - `releasePlan: "none"` without `releasePlanReason` is refused. What happened is written on the card itself - `metadata.release-plan` (the version that took it), `metadata.release-plan-exclusion` (why it was kept out) or `metadata.release-plan-note` (why no plan took it: none exists, or it is closed) - and travels back in the tool's answer, which is the card. A plan is never invented for a version nobody planned |
| REST | `GET .../release-plan` — the plans with each card's readiness; `DELETE .../release-plan/{version}?carryIntoVersion=...` — remove an unshipped version's plan. The one writer is the same store the agent's tools call, so the refusal of a released version and the carry of its cards are decided in one place |
| UI | Release screen — *Release plan*: the versions still ahead, the current one marked, the counts (finished / in work / blocked / missing), and per card its state and who holds it. Readiness is said in words ("this version can go") rather than left to be inferred from four numbers. A version that will not be released can be removed after a question that names it, with a choice of where its cards go; the screen releases nothing itself |
| Event | `release-plan.updated`, published on every change and carrying the whole document: closing a plan changes two plans at once, and a subscriber wants the picture after the change rather than half of it |

| Surface | Path |
| :-- | :-- |
| REST | `PUT .../cards/{cardId}/archive` with `{ archived, expectedRevision }` - one route for both directions, held to the same revision check as the stage route |
| REST | `POST .../cards/archive-finished` - the board's own tidy-up: every card standing in the reserved `done` stage goes to the archive in one request, and the answer says what went and what the gate refused. The body is optional: `{ cardIds: [...] }` narrows the same action to the cards named, which is how the release page asks it. The gate is asked per card, exactly as the single-card route asks it, and the reads behind it happen once for the whole request |
| MCP | `aiko_archive_card(cardId, expectedRevision)` and `aiko_restore_card(cardId, expectedRevision)`; `aiko_list_cards` takes `includeArchived`; `aiko_start_stage` and both move routes refuse a card that is in the archive |
| UI | Board - the view group's *Archive*: the cards that were put away, each with its type, the stage it came from and the moment, and a button that returns one; a card's own panel offers putting it away (only once it is finished) or bringing it back. The board's action row carries *Send the finished ones to the archive*, offered over the work alone, and its result line names the cards the gate would not take; one release's own page carries the same action narrowed to the cards that release names |
| Storage | the mark in `metadata.archivedAt` of `card.json`. No projection change: the two metric queries skip archivable cards with `json_extract`, and `ICardStore.ListAsync` keeps returning every card, because the id generator and the doctor must still see what is archived |

## 13. Concurrency and workspaces

Strategies:

- `shared`: the user's checkout;
- `worktree`: a dedicated Git worktree per execution;
- a future strategy for projects without Git.

Safe MVP defaults:

```json
{
  "workspaceMode": "shared",
  "maxConcurrentRuns": 1,
  "scopeOverlapPolicy": "ask",
  "sharedCheckoutCommitPolicy": "deny",
  "sharedCheckoutPushPolicy": "deny",
  "scopeExpansionPolicy": "ask"
}
```

The push policy is stated for the agent rather than enforced: Aiko has no push of its own (`IGitClient` reads
status, log and diff), so no execution waits on it. The field is optional on read, so a settings document
written before it existed still loads and answers `deny`.

The scope-widening policy, unlike the push one, is enforced. It also answers a different question from the
overlap policy above: overlap is about two runs declaring the same files, while this one is about a single
card needing a file outside its own declared scope. `ask` (the default, and what Aiko did while asking was its
only answer) pauses the run for the user, `allow` adds the requested files to the card's declared scope and
lets the run keep going without stopping, and `deny` refuses the request without touching the run or the
card. It is optional on read for the same reason as the push policy: a document written before it existed
answers `ask`.

The user can enable parallel shared mode. The UI keeps warning that the working tree and the Git
index are shared, changes may conflict, mix into a commit and be misattributed.

The scheduler checks leases, `blocks`, the run limit and scope overlap. External IDE changes are
not blocked. When detected, the result is flagged as requiring attribution review.

The overlap policy is enforced at start. `deny` refuses a second run whose declared scope can match the
same path as an active run, and the message names the conflicting cards; `allow` starts it and records the
same list as a warning in the execution's `ProgressSummary`; `ask` refuses the start and leaves the decision
to the person - change the policy to `allow` or finish/pause the overlapping run. `ask` creates no execution
waiting for attention: before the start there is no execution to put in that state.

Worktree mode is executed through `IWorkspaceStrategy`: the coordinator prepares
`git worktree add --detach <path> HEAD` under
`%LOCALAPPDATA%\Aiko\worktrees\<projectId>\<executionId>` before the card moves, so a worktree that cannot
be created leaves no run behind. The execution records the real mode and path. A hand-off keeps the same
worktree, and Aiko does not remove it when the stage finishes - the work in it belongs to the person. A host
without the strategy (the CLI's offline use) refuses a worktree run rather than silently using the shared
checkout.

## 14. ScopeFiles

`ScopeFiles` is an instruction. There is no hard ban.

The card stores:

- `declaredScopeFiles`;
- `actualChangedFiles`;
- the computed `outOfScopeFiles`.

Before intentionally changing something outside the scope, the agent must call the scope-expansion
request and warn the user. Policies: `ask`, `warn`, `allow`. In non-interactive `ask`, the
execution moves to `needs-attention`.

## 15. Agents and adapters

Built-in MVP adapters:

- Claude Code;
- Codex;
- Cursor;
- ZCode by Z.ai.

Next candidates: OpenCode, Windsurf, Gemini CLI, Zed and the VS Code agent.

`IAgentAdapter` is responsible for discovery, capabilities, the install plan, applying/removing
the integration, health checks, launching, pause/cancel/resume, exit classification and handoff.

Capabilities include MCP transports, config scopes, skills, commands, rules, hooks, headless
mode, resume, structured output, rate-limit detection and remote workspace.

Official adapters compile into the Native AOT application. External extensions use a declarative
manifest and templates, or a separate executable with a versioned JSON-RPC/stdio contract.
Third-party .NET DLLs are not loaded dynamically.

### 15.1 ZCode

The primary path is a local ZCode plugin with `.zcode-plugin/plugin.json`, `.mcp.json`, `skills/`,
`commands/` and hooks where needed. The fallback is a safe merge of `.zcode/config.json` and
installing `.zcode/skills`. The adapter accounts for the native config taking precedence over
`.agents/mcp.json`.

## 16. MCP

The primary transport is the Streamable HTTP of the global daemon. The endpoint is per project:

```text
POST http://127.0.0.1:<configuredPort>/mcp/projects/{projectHandle}
```

`{projectHandle}` is the project's readable slug, the same handle the UI's URLs carry; the daemon also
resolves the project's id, so a URL written before slugs existed keeps working.

`stdio` remains a compatible thin proxy and does not create a second store. The proxy runs as a
separate short-lived process:

```text
aiko-stdio --url http://127.0.0.1:<configuredPort>/mcp/projects/{projectHandle}
```

The tool surface is the agent's whole access to the project's own state, and that is the point of it: an
agent working a card reads the order with `aiko_list_work_queue` (the cards to work, ranked by the same
priority projection the board uses, each carrying the cards that block it), the board with `aiko_list_board`,
a card with `aiko_get_card` (which carries the paths of the Markdown beside it and the text of `issue.md`),
any of those documents with `aiko_get_card_artifact`, the settings with `aiko_get_settings`, the discussion
with `aiko_list_comments`, the requests a screen placed with `aiko_list_commands`, and writes a stage's
artifact with `aiko_save_card_artifact`. Opening a file under `.aiko` to learn the state of the project is a
violation of the working contract rather than a shortcut: what the agent acts on has to be what the daemon
knows, and a document written past the daemon is a document nobody else sees. A card whose subject is the
`.aiko` format itself is the exception - there the file is the work.

A card list answers thin by default, and the archive is not part of it: `aiko_list_cards` and
`aiko_list_board` return what the board shows, which is enough to find a card and decide about it, and
`aiko_get_card` reads one card whole. `fullCards` is the exception for a small, filtered set - the whole
documents of an entire project are a size nobody wants to read by accident, so `aiko_list_cards` refuses it
without `kind`, `stageId` or `search`. `search` matches a card's id or title, which answers "does this card
exist" without listing the project; `includeArchived` adds the archive and is for looking back and for audits, not for
finding current work.

Passing the URL through `AIKO_MCP_URL` is allowed. The proxy works at the raw transport level,
exits when stdin closes, reserves stdout for MCP only and accepts exclusively a loopback HTTP(S)
project endpoint. The system HTTP proxy and redirects for the daemon connection are forcibly
disabled.

The initial stable tool set:

- `aiko_get_project_context`;
- `aiko_list_links`;
- `aiko_list_cards`;
- `aiko_get_card`;
- `aiko_create_card`;
- `aiko_update_card`;
- `aiko_link_cards`;
- `aiko_add_comment`;
- `aiko_list_comments`;
- `aiko_take_card`;
- `aiko_start_stage`;
- `aiko_report_progress`;
- `aiko_request_scope_expansion`;
- `aiko_complete_stage`;
- `aiko_pause_execution`;
- `aiko_handoff_execution`;
- `aiko_resume_execution`;
- `aiko_report_agent_state`;
- `aiko_search_memory`;
- `aiko_store_memory`;
- `aiko_open_ui`.

Tool descriptions and project rules require fetching the context first. Work belongs to a stage execution:
an agent starts the stage it works in (`aiko_start_stage`, which moves the card into that stage) before it
changes any file, produces the artifacts the stage requires and completes it. `aiko_move_card` advances a
card one stage at a time and refuses to leave a stage that has no execution behind it, so a card cannot be
declared finished by moving it. A start is held to the same rule by the execution coordinator, for MCP and
REST alike: the stage exists in the card's pipeline and takes its kind, admits the agent, is the card's
current stage or the next one, and the card is not archived. The board's own move endpoint is deliberately not held to that rule - the
board is how a person corrects their own board - and `aiko doctor` reports the cards pushed past a stage
anyway, as its `card-progress` finding. MCP does not guarantee that every model will call a tool
automatically; the adapter reinforces the behavior with skills,
rules and hooks.

## 17. REST, SSE and the local UI

The MVP UI is local and available at a permanent loopback URL. The home page contains a switcher
for all registered projects. The UI can be opened manually, from the CLI, a deep link, an MCP tool
or a skill.

```text
aiko ui
```

`aiko-ui` is the canonical skill; `stitch-ui` is a possible alias.

SSE streams execution events and logs (`execution.log`); after a reconnect the client sends the last event
id. The full log is read page by page over REST -
`GET /api/v1/projects/{projectId}/executions/{executionId}/log?after=<id>&limit=<n>` - so the browser does
not hold it in memory. The card's run panel follows the stream and can stop following without stopping the
agent.

The stream carries `card.updated`, `relations.updated`, `execution.updated`, `execution.log`,
`commands.updated`, `releases.updated`, `release-plan.updated`, `discussion.updated` and
`artifacts.updated`; the screens apply them to the data they show. Replaying is what makes a reconnect
lossless: the server answers `Last-Event-ID` from the project's journal, and the live reader skips ids it
has already delivered. A returning tab re-reads the board and the card's own data as a second safety net.
The browser holds one stream per project through a SharedWorker, falling back to a per-tab EventSource
where the worker is unavailable.

## 18. Kanban projections

A projection is a saved view configuration.

Built-in views:

- `Tasks`: TaskCards by workflow;
- `Stories`: StoryCards by their own workflow with child-task aggregates;
- `Combined`: Stories as swimlanes/groups with Tasks inside; a separate group for Tasks without
  a Story.

Cards are not copied. Later the user creates custom filters by agent, status, tag, priority,
blockers, scope deviations and project. In the MVP the project switcher always exists; the
cross-project board is deferred.

## 19. Memory

A single `MemoryService`:

- durable Markdown in `.aiko/memory`;
- SQLite FTS and a graph index;
- provenance: source, card, execution, agent and timestamp;
- a vector backend is a module: off unless the project's `memorySearch` section turns it on, and then
  a `memory_vectors` table beside `memory_fts` holds one vector per Markdown section, rebuilt from
  `.aiko/memory` by the same reindex that rebuilds the full-text index. `aiko_search_memory` and
  `GET /memory/search` take `mode=fts` (the default) or `mode=semantic`; a semantic request on a
  project with the module off, or without its model installed, is refused with the reason rather than
  answered from the word index. The model is fetched on demand (`aiko model download`) and never
  bundled, so an installation that never enables the module carries no model and opens no runtime
  session.

`CLAUDE.md`, `AGENTS.md`, ZCode/Cursor rules direct the agent to the Aiko MCP and memory but do
not duplicate it. When closing a card, the agent proposes durable conclusions; saving is governed
by policy and recorded in history.

## 20. Git

By default `.aiko` is fully ignored. The wizard offers:

- `local-only`;
- `track-project-knowledge`;
- `custom`.

Full logs, secrets, sessions, locks and SQLite are never offered for committing.

Operations have `allow`, `ask`, `deny` with a global -> project -> stage -> execution hierarchy. In
parallel shared mode Git mutations get a separate warning; the safe default is `deny`.

Pushing from the shared checkout answers the same question with the same three values, and `deny` is the
default. Like the commit policy it is a rule the agent reads rather than one the daemon enforces: Aiko has no
push of its own (`IGitClient` only reads status, log and diff), so nothing pauses an execution on it. Push and
branch handling beyond this are post-MVP.

## 21. Security

- Bind to `127.0.0.1`/`::1` only by default.
- `Origin` and `Host` validation, DNS rebinding protection.
- Authentication for MCP HTTP and browser sessions.
- Secrets live outside the project in a protected user-data store.
- Aiko starts only a configured ACP executable, with the instance's environment and a scoped MCP token for
  that execution; the token is revoked when the run ends, and permission requests are confined to the
  execution's workspace.
- Permissions are split into read, project-write, process-execute and external-publish.
- Arbitrary commands get no implicit allow.
- Logs redact known secrets and have a bounded retention.
- Adapters and plugins show the install plan and trust boundaries.
- Remote access is off in the MVP.

## 22. Installation

The global installer:

- installs the executable;
- configures daemon autostart;
- offers a custom port or first uses the preferred `24560`; if it is busy, it automatically picks
  a free random port from `18000-18999` and saves the choice in the global `settings.json`;
- creates the SQLite database and local configuration;
- diagnoses the available agents.

A fresh installation is usable without manual configuration: it creates the default workflow set - the
`default` template carrying the scoring model (weights, criteria, size grid), the stage and artifact
definitions and the action and git policies. Every project made by `aiko init` copies it, so a new project
already runs with a sensible setup rather than an empty one.

`aiko init` in a project:

- registers the absolute root and issues a `projectId`;
- creates `.aiko`;
- offers a Git policy;
- shows the unified list of discovered and supported agents with independent checkboxes;
- installs all selected agent adapters in one pass;
- creates the project-scoped MCP endpoint/token;
- installs skills/rules/commands/hooks according to capabilities;
- offers workflows, default agents and action policies;
- shows the `InstallationPlan`, supports dry-run;
- runs a read-only health/context smoke test.

Configuration changes are idempotent. Removal touches only Aiko-marked entries.
The choice is not one-shot: the wizard can be run again to add or remove an individual
integration without reinstalling the others. The final combined `InstallationPlan` groups changes
and warnings by adapter; one adapter's failure does not hide the results of the others.

## 23. Reliability and audit

- Every mutation has an operation id and idempotency.
- Significant actions are recorded in an append-only SQLite event log.
- A card transition and a process launch are separate transactional steps with recovery.
- After a crash, running attempts become `needs-attention` unless the adapter proves the process
  is alive.
- Log rotation is configurable.
- Repair validates JSON schemas, references, `blocks` cycles, lost artifacts and the SQLite
  projection.
- Project data can be checked against a sealed baseline. `aiko verify` reports a document no reader can
  parse, a file the baseline lists that is gone, one that differs from it, and one that appeared since it;
  `aiko_verify_project` is the same check for an agent. The check changes nothing on disk, and sealing is a
  separate act - `aiko verify --seal`, run by the user - because a baseline that refreshed itself would fold
  a hand edit into itself and then call the result intact.
- File formats and APIs have versions and migrations.

## 24. Configuration

Levels of *application* settings: project -> workflow/stage -> card/execution. The more specific value wins.
Every effective-config endpoint shows the value and its source.

There is no general installation-wide settings document. The one exception is the launch mode: the
user-level `%LOCALAPPDATA%\Aiko\app-settings.json` holds only `launch`, and it is the value a project or a
stage that states nothing inherits (the resolution order is stage → project → user). A project is created
from a **template** (a workflow set) and owns its copy from then on: what a project does not state it does
not inherit from anything, so the template is the source of defaults rather than a level that keeps acting
on existing projects. Editing a template affects the projects created afterwards, never the ones that
already exist.

The daemon's own `settings.json` (port and similar host-level facts) is a different thing: it is
infrastructure configuration, not application settings, and is not part of the levels above.

Main groups:

- server and storage;
- UI;
- criteria, formula and size factors;
- workflows and artifacts;
- agents, assignments and fallback;
- concurrency and workspace;
- scope policies;
- action/Git policies;
- memory and retention;
- adapters.

## 25. MVP

### Stage 1. Foundation

- solution and domain model;
- versioned configuration contracts;
- the priority calculator;
- relation invariants;
- application ports;
- the global server health endpoint.

### Stage 2. Storage and projects

- global SQLite;
- `.aiko` layout and schemas;
- register/init/reindex;
- cards, relations and memory CRUD.

### Stage 3. MCP and agents

- Streamable HTTP;
- the stdio proxy;
- Claude Code, Codex, Cursor, ZCode installers;
- take/start/report/complete/handoff.

### Stage 4. Local PWA

- the Flare.Blazor shell;
- project switcher;
- Tasks/Stories/Combined;
- card editor, graph, artifacts, executions and SSE logs;
- settings and warnings.

### Stage 5. Execution loop

- process adapters;
- manual/active mode;
- policies, missing artifacts, scope warnings;
- limit detection and handoff.

### Stage 6. Hardening

- recovery/migrations;
- a security review;
- AOT publish;
- performance and concurrency tests;
- an optional worktree strategy.

## 26. MVP acceptance criteria

1. The daemon registers at least two projects and the UI switches between them.
2. Stories and Tasks are created as folders with `card.json` and Markdown.
3. Relations, blocking and effective priority are computed correctly.
4. The user changes a workflow and creates a new internal skill/status.
5. Claude Code, Codex, Cursor and ZCode pass the MCP health/context smoke test.
6. A card can be assigned to an agent, started, stopped and handed to another one.
7. History distinguishes StageExecutions and AgentAttempts.
8. Declared, actual and out-of-scope files are visible separately.
9. Parallel shared mode shows a permanent warning.
10. Tasks, Stories and Combined use the same data.
11. The full runtime log stays local; durable memory is available to the next agent.
12. After the SQLite index is deleted, it is rebuilt from `.aiko`.
13. The server listens on loopback and rejects invalid Origins.
14. Release publish passes Native AOT without unhandled AOT/trimming warnings or documents the
    temporarily accepted exceptions.

## 27. Accepted assumptions

- The canonical project directory name is `.aiko`.
- Stories and Tasks have their own workflows.
- Streamable HTTP is the primary MCP transport; stdio is a compatibility proxy.
- The local PWA is the MVP UI.
- Cross-project relations and a shared board are deferred.
- The shared checkout is the first workspace implementation; parallelism is enabled consciously.
- Custom relation types are allowed but carry no automatic semantics.
- The exact Native AOT figures are guidelines.

## 28. Requirements history

The discussion, alternatives and answers are kept in
[requirements-discussion.md](requirements-discussion.md). On any discrepancy this document is the
current normative specification, and the journal explains where the decision came from.

## 29. Implementation status

Sections 1-28 above stay normative: they are requirements, not a report. The table below says which of
them are verifiable in the code of the current version and which are still a plan, so the document is not
read as a description of a finished product where it is not one.

| § | Section | Status |
| :-- | :-- | :-- |
| 1-6 | Purpose, goals, scope, terms, context, components | Implemented |
| 7 | Storage | Implemented: `.aiko` files plus the SQLite projections (cards, relations, memory, stage transitions, daemon runs) and `reindex`. FileSystemWatcher and reconciliation are post-MVP |
| 8 | Card model | Implemented |
| 9 | Relation graph | Implemented inside a project; cross-project relations are out of scope (see §3) |
| 10 | Priority | Implemented, including recursion through parent stories |
| 11 | Workflows and internal skills | Workflow and its editor are implemented; the base `aiko-*` skills are written by the adapters; the wider skill catalogue is in progress |
| 12 | Execution and handoff | Implemented: launch modes, the ACP runner, the execution log, automatic rate-limit handoff and restart recovery; workspace/diff inside the handoff document remain partial |
| 13 | Concurrency and workspaces | Implemented: run limit, per-card and per-project locks, shared and worktree workspaces (one worktree per execution; a handoff keeps it) |
| 14 | ScopeFiles | Implemented, including the out-of-scope report |
| 15 | Agents and adapters | Implemented: Claude Code, Codex, Cursor, ZCode |
| 16 | MCP | Implemented: project-scoped and daemon-level endpoints, REST parity on stage validation |
| 17 | REST, SSE and the local UI | Implemented; SSE with watermark, replay and project checking, plus the paged execution log |
| 18 | Kanban projections | Implemented (Tasks / Stories / Combined) |
| 19 | Memory | Implemented on FTS5 |
| 20 | Git | Implemented: reading the repository (branch, changes, log, the diff of a card's files) by running the `git` client, plus the commit policies; push and branch handling are post-MVP |
| 21 | Security | Implemented: loopback binding, access token, browser pairing, `Host`/`Origin` checks |
| 22 | Installation | Implemented: `install.ps1`, user-scope skills and MCP configuration, binary update and removal. The interactive TUI installer and autostart are post-MVP |
| 23 | Reliability and audit | Implemented: event journal, replay and health; the daemon log and the event journal are bounded by a configurable retention |
| 24 | Configuration | Implemented: templates (workflow sets) as the source of defaults - copied at init, captured from a project, imported/exported and applied explicitly; project overrides and the effective source in the response |
| 25-27 | MVP, acceptance criteria, assumptions | Met, except for what is marked post-MVP above |
| 28 | Requirements history | - |

The comparison was made against the code and the tests of the current version: `dotnet test Aiko.slnx`
(the number of checks is in the README).

