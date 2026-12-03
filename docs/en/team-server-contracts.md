# Team server contracts

Status: **contract proposal**, not an implemented capability. Local mode stays as it is; nothing in this
document is a promise that team mode ships in the current release. Source: the card artifacts
`EPIC-10/analysis.md` and `STORY-46/analysis.md`.

This ADR fixes the terms the team server, the PWA and the local client share, so that the implementation
tasks and the permission catalog (`docs/en/team-api-permissions.md`) speak one language.

## 1. Scope

In scope: modes, component boundaries, identity, the project access boundary, API compatibility, the new
DTO contracts, and the classes of operations the permission catalog assigns.

Out of scope: multi-server federation, CRDT editing, two-way offline synchronization, organization
billing, and automatic agent launch (EPIC-9). The first delivery targets a self-hosted server for one
team, with PostgreSQL and an external OIDC issuer.

## 2. Modes

| Mode | Store | Identity | Transport | Authority |
| --- | --- | --- | --- | --- |
| Local (today) | `.aiko` files + SQLite | one bearer token, local cookie | loopback HTTP | local daemon |
| Team | PostgreSQL | OIDC user + sessions, agent grants | HTTPS through a reverse proxy | team server |

- The mode is chosen explicitly (`Aiko:Mode=Local|Team`). There is no automatic fallback: a team server
  that cannot reach PostgreSQL or its issuer does not start as a local one.
- A project has exactly one writer authority at a time: either the local daemon or the team server.
  Concurrent writes to both are not supported.
- Local mode keeps file + SQLite and the loopback security model. Team mode forbids the legacy master
  token and `AIKO_INSECURE`.

## 3. Component boundaries

| Component | Owns | Does not own |
| --- | --- | --- |
| Domain | cards, workflows, scoring, relations — pure rules, no I/O | identity, storage, transport |
| Application | use cases, `Actor`, `ProjectAccess`, transaction ports | HTTP, cookies, SQL, processes |
| Server | REST/MCP transport, OIDC login, session cookies, authorization middleware, SSE | local filesystem paths of a user's machine |
| PWA | static client, same-origin calls, capabilities bootstrap, private state keys | tokens in `localStorage`, server secrets |
| CLI / stdio | server profiles, credentials from the OS store, HTTP MCP | reuse of a local daemon token on another host |
| Connector | device enrollment, workspace bindings, local Git, editor and file operations | project ACL, other users' workspaces |

- Domain stays identity-free. Authorization is evaluated in Application against an `Actor` resolved by
  the transport.
- The board is a projection of a project, not an access boundary. `projectId` is the boundary; `slug` is
  an alias that may change.
- The absolute local path of a workspace belongs to `WorkspaceBinding` (Connector). It never appears in
  a shared DTO.

## 4. Identity and Actor

Every request is executed as exactly one `Actor`:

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
- Permissions are checked in Application before the mutation and again inside the transaction. Hiding a
  button in the PWA is not a check.
- Execution, command and artifact operations verify the object's actual `projectId`, `cardId`,
  `executionId` and ownership — a random UUID is not a permission.
- Revoking a membership, session or device stops subsequent reads, writes and events; replay of an
  idempotency result is checked against current permissions too.

Role classes:

| Class | Typical holder |
| --- | --- |
| Viewer | reads the project, board, history, artifacts |
| Contributor | writes cards, comments, artifacts; runs/pauses within policy |
| Maintainer | workflows, scoring, links, project settings, human approvals |
| Owner | memberships, ownership transfer, export, deletion |

## 5. Project boundary and local paths

- `projectId` is generated once and never changes. Card ids, relations and events are scoped by it.
- `slug`/handle is a readable alias used in URLs and MCP endpoints. Every lookup resolves the alias to
  the canonical id, and only then checks permissions.
- A linked project is readable only with access to both sides. Missing access answers 404, not 403;
  a visible resource with a forbidden action answers 403; a missing identity answers 401.
- `WorkspaceBinding` maps `(server, device, projectId, workspaceId)` to a local directory. The server
  never infers a path from another machine; the Connector reports only capabilities the device allows.
- Lists, linked queues, search, analytics, event history and export are filtered by the same rules as
  single-object reads.

## 6. API compatibility and error codes

- `/api/v1` is kept where the contract does not change. Incompatible DTOs get an explicit new version
  or a transitional endpoint; the server never silently ignores unknown fields of a different contract.
- `GET /api/v1/me` returns `serverId`, `apiVersion` and `capabilities`. A client that requires a missing
  capability shows an update instead of writing unknown JSON.
- Mutations that change a revision require `expectedRevision` or `If-Match`; a missing precondition is
  428, a revision conflict is 409, a failed HTTP precondition is 412. All three carry the same
  `ConflictDto` with the current revision and no foreign data.
- Idempotency is keyed by `actorId + projectId + operation + requestId` plus a payload hash. The same
  key and payload return the same result; a different payload is a conflict. The result record is
  written in the same transaction as the business change.
- Events are at-least-once. Ordering uses a sequence and an epoch; a gap or an epoch change tells the
  client to reload a snapshot. SSE is authenticated by membership and session and is closed on revoke.

## 7. DTO contracts

Source-generated JSON, camelCase. These are drafts; TASK-415 maps operations to them and the first team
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

public sealed record ConflictDto(
    string Code, string Message, long? CurrentRevision, string? CurrentVersion);

public sealed record EventCursorDto(
    long Sequence, string Epoch, bool ResetRequired, long? SnapshotRevision);

public enum ErrorCode { Unauthorized, Forbidden, NotFound, Conflict, PreconditionRequired }
```

Rules:

- `ProjectDto` never contains `rootPath`. A path exists only in `WorkspaceBindingDto` owned by Connector.
- `MeDto.Capabilities` is the intersection of server capabilities and the actor's grants.
- `ConflictDto` is shared by 409, 412 and 428 and never leaks data of another project.
- No DTO carries credentials, master tokens, machine diagnostics or another user's private prompt.
- Nested objects keep `projectId`; `cardId` is unique within a project.
- Markdown is stored with versions and size limits; a binary object store is deferred.

## 8. Permission classes

The full catalog is TASK-415. Operations fall into one of these classes:

| Class | Meaning |
| --- | --- |
| `viewer` | read an accessible project |
| `contributor` | write cards, comments, artifacts; manual execution control within policy |
| `maintainer` | workflows, scoring, links, project settings, human approval |
| `owner` | memberships, ownership transfer, export, project deletion |
| `instance-admin` | installation diagnostics, templates, update/shutdown |
| `local-only` | filesystem, editor open, local Git, installation and uninstallation |
| `agent` | MCP operations constrained by the actor's grant and both project policies |

## 9. Local-only and admin-only operations

These stay out of the public team API:

- `/api/v1/fs/directories`, `/api/v1/projects/{id}/cards/{cardId}/artifact/open`;
- `/api/v1/projects/{id}/git`, installation and uninstallation endpoints;
- `/api/v1/system/shutdown`, `/api/v1/system/diagnostics`, agent installation endpoints;
- templates and global settings, which only an instance administrator may change.

Their replacement in team mode is a Connector job or an administrative control plane, never a normal
project-user endpoint. A project role never grants OS operations on another person's machine.

## 10. Implementation checklist

1. Add `Actor` and `ProjectAccess` to Application; no transport changes their values.
2. Add `Me`, capabilities and version negotiation to the API before the first permission catalog row is
   enforced.
3. Keep local mode behind the same Application contracts; do not fork use cases per mode.
4. Ensure every mutation validates its object's `projectId` and revision, not only the route.
5. Ship the permission catalog (TASK-415) with the first team slice and keep it covered by a spec.
6. Run the compatibility spike (TASK-416) before choosing AOT; fall back to a JIT team-host if needed.

## References

- EPIC-10 analysis — the architectural proposal, card artifact `EPIC-10/analysis.md`.
- STORY-46 analysis — the contract decisions and the spike result, card artifact `STORY-46/analysis.md`.
- Permission catalog — `team-api-permissions.md` in this directory (TASK-415).
