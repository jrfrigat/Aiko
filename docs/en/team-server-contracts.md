# Team server contracts: relay model

Status: **contract proposal**, not an implemented capability. Local mode stays as it is; nothing in this
document promises that the relay ships in the current release. Source: the card artifacts
`EPIC-10/analysis.md` and `STORY-46/analysis.md`.

This ADR fixes the terms shared by the projects server, the PWA and the local client. It follows the
model the product owner set on 2026-12-03: a **separate relay / shared projects server with Git-like
logic** — a local project connects to the server and is mapped to a server project. The earlier model, in
which the team server replaced the local project, no longer applies.

## 1. Scope

In scope: modes, relay topology, project mapping, card identity and numbering, synchronization
operations, Actor, API compatibility, DTO contracts and permission classes.

Out of scope: CRDT editing, multi-server federation, two-way background synchronization, organization
billing, and automatic agent launch (EPIC-9).

## 2. Topology and modes

```mermaid
flowchart LR
    L1[Local project A<br/>files + SQLite] <-->|connect, map, pull, push| R[Projects server<br/>relay + shared store]
    L2[Local project B<br/>files + SQLite] <-->|connect, map, pull, push| R
    W[PWA / web client] <--> R
    IDP[OIDC issuer] <--> R
```

- The **projects server** is the shared hub: it stores the state of mapped projects, serves events, and
  relays changes between connected clients. It knows no local filesystem paths.
- A **local project** remains files + SQLite and stays the working environment. The user works locally
  and synchronizes explicitly, like pushing to and pulling from a Git remote.
- A **project mapping** ties a local project to a server project: `localProjectId ↔ serverProjectId`.
  In v1 a local project has one upstream; different devices may map the same server project to their
  own local copies.
- The server is the authority for the shared state of a mapped project; the local project is a replica
  with pending changes. Until a change is pushed, the server does not know it.

| Mode | Local copy | Server mapping | Typical use |
| --- | --- | --- | --- |
| Local | yes | no | today's offline-first Aiko |
| Local+Remote | yes | yes | a team working from their own checkouts |
| Remote-only | no | yes | browser/PWA working directly with the server |

The mode is explicit. There is no automatic fallback and no hidden background synchronization.

## 3. Card identity and numbering

Today `cardId` (`TASK-42`) is both identity and display number. The relay cannot keep that: two local
projects may both have `TASK-5`, and the server project has its own numbers. The contract therefore
separates the two.

| Concept | Scope | Mutability | Purpose |
| --- | --- | --- | --- |
| `cardUid` | global | never changes | the only identity used by synchronization, relations and mapping |
| `cardId` | one project | assigned by that project, never renumbered | the human-readable number shown in URLs and UI |
| server `cardId` | server project | assigned on first push | the canonical display number in the shared project |
| local `cardId` | local project | assigned locally | the display number the local user sees |

Rules:

- `cardUid` is a GUID created with the card. It travels in every sync DTO. A duplicate UID in an import
  is an error, not an automatic merge.
- The server numbers new cards monotonically per card type within the server project. The first push of
  a local card assigns its server number; existing numbers are never changed.
- A pull into a fresh local project assigns local numbers from the local project's own sequence and
  stores the server number as an alias. The UI shows "local / server" so a person can follow the
  correspondence.
- Equal numbers in different projects are different cards. They receive different server numbers when
  pushed. Within one project two `cardUid`s cannot share a number.
- Relations and structured references resolve by `cardUid`; the number is only a label. Free text in
  comments and artifacts is not rewritten: `TASK-5` typed by a person stays text, and the UI shows the
  local and server numbers next to it.
- Cards that predate the relay get a `cardUid` during migration. Until they are synchronized, a missing
  UID is allowed; the first sync persists it.
- A local number is never the identity of a pending push. Idempotency and conflict checks use `cardUid`.

Example: one card seen from two local projects and the server.

| Local project A | Server project | Local project B |
| --- | --- | --- |
| `TASK-5` (uid `8f2c…`) | `TASK-41` (uid `8f2c…`) | `TASK-12` (uid `8f2c…`) |

## 4. Component boundaries

| Component | Owns | Does not own |
| --- | --- | --- |
| Domain | cards, workflows, scoring, relations — pure rules, no I/O | identity, storage, transport, sync |
| Application | use cases, `Actor`, `ProjectAccess`, sync port | HTTP, cookies, SQL, processes |
| Server | REST/MCP transport, OIDC login, sessions, authorization, shared store, SSE | local filesystem paths |
| Connector / sync client | remote profiles, mapping, push/pull/status, translation between local files/SQLite and server DTOs | project ACL, another user's workspace |
| PWA | static client, same-origin calls, capabilities bootstrap, private state keys | tokens in `localStorage`, server secrets |
| CLI / stdio | server and remote profiles, credentials from the OS store, HTTP MCP | reuse of a local daemon token on another host |

Domain stays identity-free. Authorization is evaluated in Application against an `Actor` resolved by the
transport. The absolute path of a workspace exists only in the Connector and its local mapping.

## 5. Identity and Actor

```csharp
public enum ActorKind { User, Agent, Service, System }

public sealed record Actor(
    ActorKind Kind,
    string Id,             // internal Aiko id, never issuer/sub or adapter id
    string? SponsorId,     // agent: the user who granted; service: the owner
    ProjectRole Role,
    IReadOnlySet<string> Capabilities);
```

Rules:

- `author`, `agentAdapterId` and `userConfirmed` in tool arguments are **labels declared by the caller**,
  not proof of identity. The server takes the Actor from the verified session or token.
- `userConfirmed=true` from an agent never replaces a human approval for scope, commit, memory or
  cross-project writes.
- An agent cannot approve its own request, change ACL, or grant itself capabilities.
- Permissions are checked in Application before the mutation and again inside the transaction.
- Execution, command and artifact operations verify the object's actual `projectId`, `cardId`,
  `executionId` and ownership; a random UUID is not a permission.
- Revoking a membership, session or device stops subsequent reads, writes and events; replay of an
  idempotency result is checked against current permissions too.

Roles: Viewer (read), Contributor (cards, comments, artifacts, own sync), Maintainer (workflows, scoring,
links, settings, conflict resolution), Owner (memberships, mapping changes, export, deletion).

## 6. Project boundary and local paths

- `serverProjectId` is generated once and never changes. `slug` is a readable alias resolved before any
  permission check. The local project keeps its own `localProjectId`; mapping is explicit.
- A local project has one upstream in v1. Re-pointing or removing the mapping requires the local owner
  and a permitted role on the server project, and is always explicit.
- The server never receives a local path. A `WorkspaceBinding` is a local record; the server keeps only a
  device/project reference and the capabilities the device allows.
- A linked project is readable only with access to both sides. Missing access answers 404, not 403; a
  visible resource with a forbidden action answers 403; a missing identity answers 401.
- Lists, linked queues, search, analytics, history and export are filtered by the same rules as
  single-object reads.

## 7. Synchronization

- **Connect**: the user signs in, selects an existing server project or creates one, then maps the local
  project. The mapping is stored locally; the server records a device binding without a local path.
- **Pull**: server → local. New `cardUid`s become local cards with local numbers; changed cards apply by
  revision; deleted cards are marked, not silently erased. A pull never overwrites an unpushed local
  change; it reports a conflict.
- **Push**: local → server. New cards receive server numbers; updates carry `expectedRevision`; a stale
  revision returns `ConflictDto` and waits for a human decision.
- **Status**: which `cardUid`s are ahead or behind, which conflict, and how many changes are pending.
- **Conflicts** are explicit. There is no silent merge and no CRDT in v1. `ConflictDto` carries the
  `cardUid`, the current revision and no foreign data. The user resolves by choosing a side or editing.
- **Idempotency**: `actorId + serverProjectId + operation + requestId` plus a payload hash. Repeating a
  push with the same key and payload returns the first result; a different payload is a conflict. The
  result is written in the same transaction as the change.
- **Events** are at-least-once with a sequence and an epoch. A gap or epoch change tells the client to
  reload a snapshot. SSE is authenticated and closed on revoke.
- **Offline**: local changes accumulate as pending; the server does not know them until push. There is no
  hidden two-way synchronization.

## 8. API compatibility and error codes

- `/api/v1` is kept where the contract does not change. Incompatible DTOs get an explicit new version or
  a transitional endpoint; the server never silently ignores unknown fields of another contract.
- `GET /api/v1/me` returns `serverId`, `apiVersion` and `capabilities`. A client that requires a missing
  capability shows an update instead of writing unknown JSON.
- Mutations require `expectedRevision` or `If-Match`; missing precondition is 428, revision conflict is
  409, failed HTTP precondition is 412. All three carry the same `ConflictDto` with the current revision
  and, for card sync, the `cardUid`.
- Sync operations report partial results per card: accepted UIDs, rejected UIDs with `ConflictDto`, and
  the server-assigned numbers for newly accepted cards. A push is not "all or nothing" across unrelated
  cards.

## 9. DTO contracts

Source-generated JSON, camelCase. These are drafts; TASK-415 maps operations to them and the first relay
slice may still add fields.

```csharp
public sealed record MeDto(
    string UserId, string DisplayName, string? Email, bool EmailVerified,
    string ServerId, string ApiVersion, IReadOnlyList<string> Capabilities);

public sealed record ProjectDto(
    string Id, string Slug, string Name, string Status, long Revision,
    ProjectRole Role, IReadOnlyList<string> Capabilities);

public enum ProjectRole { Viewer, Contributor, Maintainer, Owner }

public sealed record MembershipDto(
    string UserId, string DisplayName, ProjectRole Role, long Revision, bool Active);

public sealed record InvitationDto(
    string Id, ProjectRole Role, DateTimeOffset ExpiresAt, string? InvitedEmail);

public sealed record ActorDto(ActorKind Kind, string Id, string? SponsorId);

public sealed record RemoteProjectDto(
    string ServerProjectId, string Slug, string Name, long Revision, ProjectRole Role);

public sealed record ProjectMappingDto(
    string LocalProjectId, string ServerProjectId, string RemoteName,
    MappingState State, DateTimeOffset? LastPulledAt, DateTimeOffset? LastPushedAt);

public enum MappingState { Connected, Disconnected, Diverged }

public sealed record CardIdentityDto(
    string CardUid, string LocalCardId, string? ServerCardId);

public sealed record SyncStatusDto(
    IReadOnlyList<CardIdentityDto> PendingPush,
    IReadOnlyList<CardIdentityDto> PendingPull,
    IReadOnlyList<CardIdentityDto> Conflicts);

public sealed record ConflictDto(
    string Code, string Message, long? CurrentRevision, string? CurrentVersion,
    string? CardUid);

public sealed record EventCursorDto(
    long Sequence, string Epoch, bool ResetRequired, long? SnapshotRevision);

public enum ErrorCode { Unauthorized, Forbidden, NotFound, Conflict, PreconditionRequired }
```

Rules:

- `ProjectDto` never contains `rootPath`. A path exists only in the local mapping record owned by the
  Connector. `ProjectMappingDto` is a local contract; it is never returned by the server.
- `MeDto.Capabilities` is the intersection of server capabilities and the actor's grants.
- `cardUid` is the only card identity in sync DTOs; local and server `cardId`s are display aliases.
- `ConflictDto` is shared by 409, 412 and 428 and never leaks data of another project.
- No DTO carries credentials, master tokens, machine diagnostics or another user's private prompt.
- Markdown is stored with versions and size limits; a binary object store is deferred.

## 10. Permission classes

The full catalog is TASK-415. Operations fall into one of these classes:

| Class | Meaning |
| --- | --- |
| `viewer` | read an accessible project |
| `contributor` | write cards, comments, artifacts; pull/push own pending changes; manual execution control within policy |
| `maintainer` | workflows, scoring, links, settings, conflict resolution, project-level sync |
| `owner` | memberships, mapping re-point or removal, ownership transfer, export, deletion |
| `instance-admin` | installation diagnostics, templates, update/shutdown, server-wide settings |
| `local-only` | filesystem, editor open, local Git, installation and uninstallation |
| `agent` | MCP operations constrained by the actor's grant and both project policies |

Connect and map require a Maintainer (or Owner) role on the server project and ownership of the local
device. Pull and push of one's own pending changes require Contributor. Resolving a conflict that changes
shared state requires Maintainer. A project role never grants OS operations on another person's machine.

## 11. Local-only and admin-only operations

These stay out of the public API:

- `/api/v1/fs/directories`, `/api/v1/projects/{id}/cards/{cardId}/artifact/open`;
- `/api/v1/projects/{id}/git`, installation and uninstallation endpoints;
- `/api/v1/system/shutdown`, `/api/v1/system/diagnostics`, agent installation endpoints;
- templates and global settings, which only an instance administrator may change.

In relay mode their replacement is a Connector job or an administrative control plane, never a normal
project-user endpoint.

## 12. Implementation checklist

1. Add `cardUid` to the card model and a migration; sync, relations and idempotency use it.
2. Add remote profiles and a local mapping store; the server records a device binding, never a path.
3. Add `Me`, capabilities and version negotiation before enforcing the first catalog row.
4. Implement status → pull → push with explicit conflicts and per-card results.
5. Ship the permission catalog (TASK-415) with the first relay slice and keep it covered by a spec.
6. Keep the local project on the same Application contracts; do not fork use cases per mode.
7. Ship the relay host as JIT by default (TASK-416); Native AOT only after a CI publish and runtime drill.

## 13. Risks

- Double numbering makes free text with card numbers ambiguous; structured references use `cardUid` and
  the UI shows both numbers.
- Without CRDT, concurrent edits conflict; explicit pull/push and `ConflictDto` are the answer.
- AOT + OIDC runtime is unverified; JIT is the agreed fallback.
- A wrong mapping could push a local project into the wrong server project; connect/map is explicit and
  shows the target, never guesses.
- A duplicate `cardUid` during import is an error; no automatic merge.

## References

- EPIC-10 analysis — the architectural proposal, card artifact `EPIC-10/analysis.md`.
- STORY-46 analysis — the relay decisions, card identity and spike result, card artifact
  `STORY-46/analysis.md`.
- Permission catalog — `team-api-permissions.md` in this directory (TASK-415).
