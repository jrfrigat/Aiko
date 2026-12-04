# Team API permissions

How every current REST route and MCP tool is classified for the relay model described in
`team-server-contracts.md`. This is a contract, not an implementation: the columns say which permission
class an operation will require once the relay exists, and how the current server behaves today.

Classes: `viewer`, `contributor`, `maintainer`, `owner`, `instance-admin`, `local-only`. Every MCP call
additionally requires an agent grant and an Actor; a grant never exceeds the sponsor's current rights.
Refusal codes: **401** without identity, **403** for a visible object with a forbidden action, **404**
for a missing or invisible object (a private project is never revealed by 403).

The block between the `current-operations` markers is machine-checked against
`src/Aiko.Server/Endpoints` and `src/Aiko.Server/Mcp` by `PermissionCatalogSpecs`; keep it exactly in
sync with the code. The relay surface after the block is planned and is not checked for existence.

## Current operations

<!-- current-operations:start -->

### Projects, settings and analytics

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/projects` | GET | `viewer` | membership list | 401 |
| `/api/v1/projects/initialize` | POST | `local-only` | local project root | 403 in team mode |
| `/api/v1/projects/{}` | GET, DELETE | `viewer` / `owner` | project | 401/403/404 |
| `/api/v1/projects/{}/activity` | GET | `viewer` | project | 401/403/404 |
| `/api/v1/projects/{}/analytics` | GET | `viewer` | project | 401/403/404 |
| `/api/v1/projects/{}/apply-template` | POST | `maintainer` | project, template | 401/403/404 |
| `/api/v1/projects/{}/board` | GET | `viewer` | project | 401/403/404 |
| `/api/v1/projects/{}/reindex` | POST | `maintainer` | project | 401/403/404 |
| `/api/v1/projects/{}/settings` | GET, PUT | `viewer` / `maintainer` | project | 401/403/404 |
| `/api/v1/projects/{}/settings/document` | GET, PUT | `viewer` / `maintainer` | project | 401/403/404 |
| `/api/v1/settings/user` | GET, PUT | `viewer` / `instance-admin` | installation settings | 401/403/404 |

### Cards, artifacts and discussion

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/cards` | POST | `contributor` | project, card | 401/403/404 |
| `/api/v1/projects/{}/cards/{}` | PUT | `contributor` | card, revision | 401/403/404/409 |
| `/api/v1/projects/{}/cards/archive-finished` | POST | `maintainer` | project | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/archive` | PUT | `contributor` | card, revision | 401/403/404/409 |
| `/api/v1/projects/{}/cards/{}/artifact` | GET, PUT | `viewer` / `contributor` | card, artifact | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/artifact/download` | GET | `viewer` | card, artifact | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/artifact/import` | POST | `contributor` | card, artifact | 401/403/404/409 |
| `/api/v1/projects/{}/cards/{}/artifact/open` | POST | `local-only` | local file manager/editor | 403 in team mode |
| `/api/v1/projects/{}/cards/{}/artifacts` | GET | `viewer` | card | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/diff` | GET | `local-only` | local workspace | 403 in team mode |
| `/api/v1/projects/{}/cards/{}/discussion` | GET, POST | `viewer` / `contributor` | card | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/estimate` | POST | `contributor` | card, revision | 401/403/404/409 |
| `/api/v1/projects/{}/cards/{}/release` | GET | `viewer` | card, release | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/stage` | PUT | `contributor` | card, stage, revision | 401/403/404/409 |
| `/api/v1/projects/{}/relations/{}` | DELETE | `contributor` | relation, project | 401/403/404 |

### Executions and commands

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/cards/{}/executions` | GET, POST | `viewer` / `contributor` | card, execution | 401/403/404 |
| `/api/v1/projects/{}/executions/{}` | GET | `viewer` | execution's project | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/cancel` | POST | `contributor` | execution, attempt | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/commit-approval` | POST | `maintainer` | execution, human approval | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/complete` | POST | `contributor` | execution, attempt | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/handoff` | POST | `contributor` | execution, attempt | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/launch` | POST | `contributor` | execution, attempt | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/log` | GET | `viewer` | execution's project | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/pause` | POST | `contributor` | execution, attempt | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/resume` | POST | `contributor` | execution, attempt | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/scope-expansion` | POST | `contributor` | execution, card scope | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/scope-response` | POST | `maintainer` | execution, human approval | 401/403/404 |
| `/api/v1/projects/{}/commands` | GET, POST | `viewer` / `contributor` | project, command | 401/403/404 |
| `/api/v1/projects/{}/commands/{}` | GET | `viewer` | command's project | 401/403/404 |
| `/api/v1/projects/{}/commands/{}/cancel` | POST | `contributor` | command, command owner | 401/403/404 |
| `/api/v1/projects/{}/commands/{}/claim` | POST | `contributor` | command, agent grant | 401/403/404 |
| `/api/v1/projects/{}/commands/{}/complete` | POST | `contributor` | command, agent grant | 401/403/404 |
| `/api/v1/projects/{}/commands/{}/fail` | POST | `contributor` | command, agent grant | 401/403/404 |

### Events and activity

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/activity` | GET | `viewer` | accessible projects | 401 |
| `/api/v1/projects/{}/events` | GET | `viewer` | project, session | 401/403/404 |
| `/api/v1/projects/{}/events/history` | GET | `viewer` | project | 401/403/404 |

### Memory

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/memory` | GET | `viewer` | project memory | 401/403/404 |
| `/api/v1/projects/{}/memory/document` | GET, PUT, DELETE | `viewer` / `maintainer` | project memory, revision | 401/403/404/409 |
| `/api/v1/projects/{}/memory/search` | GET | `viewer` | accessible projects | 401/403/404 |

### Links and linked work

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/links` | GET | `viewer` | both projects | 401/403/404 |
| `/api/v1/projects/{}/links/{}` | PUT, DELETE | `maintainer` | link, both projects | 401/403/404 |

### Releases

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/release` | GET | `viewer` | project | 401/403/404 |
| `/api/v1/projects/{}/release-plan` | GET | `viewer` | project | 401/403/404 |
| `/api/v1/projects/{}/release-plan/{}` | DELETE | `maintainer` | plan, project | 401/403/404 |
| `/api/v1/projects/{}/releases` | GET | `viewer` | project | 401/403/404 |
| `/api/v1/projects/{}/releases/{}` | GET | `viewer` | release, project | 401/403/404 |

### Workflows

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/workflows` | POST | `maintainer` | project, workflow | 401/403/404 |
| `/api/v1/projects/{}/workflows/{}` | PUT, DELETE | `maintainer` | workflow, revision | 401/403/404/409 |
| `/api/v1/projects/{}/workflows/{}/rename` | POST | `maintainer` | workflow, cards | 401/403/404 |

### Agents and installation (local or operator)

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/agents` | GET | `local-only` | local adapter discovery | 403 in team mode |
| `/api/v1/agents/claude-code/launch-probe` | GET | `local-only` | local Claude Code CLI check | 403 in team mode |
| `/api/v1/agents/{}/installation` | POST, DELETE | `instance-admin` | host installation | 401/403 |
| `/api/v1/agent-configs` | GET | `local-only` | local agent configs | 403 in team mode |
| `/api/v1/agent-configs/{}` | PUT | `local-only` | local agent config | 403 in team mode |
| `/api/v1/projects/{}/agent-configs` | GET | `local-only` | local project agent configs | 403 in team mode |
| `/api/v1/projects/{}/agent-configs/{}` | PUT | `local-only` | local project agent config | 403 in team mode |
| `/api/v1/projects/{}/agent-route` | POST | `maintainer` | project routing | 401/403/404 |
| `/api/v1/projects/{}/installation` | GET, POST | `instance-admin` | host installation, project | 401/403/404 |
| `/api/v1/projects/{}/installation-plan` | POST | `instance-admin` | host installation, project | 401/403/404 |
| `/api/v1/projects/{}/uninstallation` | POST | `instance-admin` | host installation, project | 401/403/404 |
| `/api/v1/projects/{}/uninstallation-plan` | POST | `instance-admin` | host installation, project | 401/403/404 |

### Local filesystem and Git

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/fs/directories` | GET | `local-only` | local filesystem | 403 in team mode |
| `/api/v1/projects/{}/git` | GET | `local-only` | local workspace | 403 in team mode |

### Templates and system

| Operation | Methods | Class | Object | Refusal |
| --- | --- | --- | --- | --- |
| `/api/v1/templates` | GET, POST | `instance-admin` | instance templates | 401/403 |
| `/api/v1/templates/{}` | GET, PUT, DELETE | `instance-admin` | template | 401/403/404 |
| `/api/v1/templates/{}/export` | POST | `instance-admin` | template | 401/403/404 |
| `/api/v1/templates/{}/settings` | PUT | `instance-admin` | template settings | 401/403/404 |
| `/api/v1/templates/{}/workflows` | POST | `instance-admin` | template workflows | 401/403/404 |
| `/api/v1/templates/{}/workflows/{}` | PUT, DELETE | `instance-admin` | template workflow | 401/403/404 |
| `/api/v1/templates/from-project` | POST | `owner` | source project, instance templates | 401/403/404 |
| `/api/v1/templates/import` | POST | `instance-admin` | instance templates | 401/403 |
| `/api/v1/system` | GET | `instance-admin` | host diagnostics | 401/403 |
| `/api/v1/system/diagnostics` | GET | `instance-admin` | host diagnostics | 401/403 |
| `/api/v1/system/shutdown` | POST | `instance-admin` | host control plane | 401/403 |

### MCP tools

Every tool also requires an agent grant; the class below is the permission the sponsor must be able to
delegate for the tool's project.

| Tool | Class | Object | Refusal |
| --- | --- | --- | --- |
| `aiko_get_card` | `viewer` | card's project | 401/403/404 |
| `aiko_get_card_artifact` | `viewer` | card, artifact | 401/403/404 |
| `aiko_list_board` | `viewer` | project | 401/403/404 |
| `aiko_list_cards` | `viewer` | project | 401/403/404 |
| `aiko_list_comments` | `viewer` | card | 401/403/404 |
| `aiko_list_commands` | `viewer` | project | 401/403/404 |
| `aiko_list_linked_work` | `viewer` | both projects | 401/403/404 |
| `aiko_list_links` | `viewer` | both projects | 401/403/404 |
| `aiko_list_projects` | `viewer` | memberships | 401 |
| `aiko_list_release_plans` | `viewer` | project | 401/403/404 |
| `aiko_list_releases` | `viewer` | project | 401/403/404 |
| `aiko_list_work_queue` | `viewer` | accessible projects | 401 |
| `aiko_search_memory` | `viewer` | accessible projects | 401/403/404 |
| `aiko_get_settings` | `viewer` / `instance-admin` | project or instance | 401/403/404 |
| `aiko_verify_project` | `viewer` | project | 401/403/404 |
| `aiko_list_memory_candidates` | `maintainer` | project memory | 401/403/404 |
| `aiko_list_templates` | `instance-admin` | instance templates | 401/403 |
| `aiko_add_comment` | `contributor` | card | 401/403/404 |
| `aiko_archive_card` | `contributor` | card, revision | 401/403/404/409 |
| `aiko_claim_command` | `contributor` | command, agent grant | 401/403/404 |
| `aiko_complete_stage` | `contributor` | execution, attempt | 401/403/404 |
| `aiko_create_card` | `contributor` | project | 401/403/404 |
| `aiko_create_card_in_project` | `contributor` | both projects, policy | 401/403/404 |
| `aiko_estimate_card` | `contributor` | card, revision | 401/403/404/409 |
| `aiko_finish_command` | `contributor` | command, agent grant | 401/403/404 |
| `aiko_handoff_execution` | `contributor` | execution, attempt | 401/403/404 |
| `aiko_link_cards` | `contributor` | both cards' projects | 401/403/404 |
| `aiko_move_card` | `contributor` | card, revision | 401/403/404/409 |
| `aiko_pause_execution` | `contributor` | execution, attempt | 401/403/404 |
| `aiko_propose_memory` | `contributor` | project memory candidate | 401/403/404 |
| `aiko_report_agent_state` | `contributor` | execution, attempt | 401/403/404 |
| `aiko_report_commit` | `contributor` | execution, project | 401/403/404 |
| `aiko_report_progress` | `contributor` | execution, attempt | 401/403/404 |
| `aiko_restore_card` | `contributor` | card, revision | 401/403/404/409 |
| `aiko_resume_execution` | `contributor` | execution, attempt | 401/403/404 |
| `aiko_save_card_artifact` | `contributor` | card, artifact | 401/403/404 |
| `aiko_start_stage` | `contributor` | card, stage, blockers | 401/403/404 |
| `aiko_start_linked_stage` | `contributor` | both projects, link, policy | 401/403/404 |
| `aiko_store_memory` | `contributor` | project memory | 401/403/404 |
| `aiko_take_card` | `contributor` | accessible projects | 401/403/404 |
| `aiko_unlink_cards` | `contributor` | relation, both projects | 401/403/404 |
| `aiko_update_card` | `contributor` | card, revision | 401/403/404/409 |
| `aiko_close_release_plan` | `maintainer` | plan, project | 401/403/404 |
| `aiko_delete_release_plan` | `maintainer` | plan, project | 401/403/404 |
| `aiko_link_project` | `maintainer` | both projects | 401/403/404 |
| `aiko_record_release` | `maintainer` | release, project | 401/403/404 |
| `aiko_reindex` | `maintainer` | project | 401/403/404 |
| `aiko_resolve_memory_candidate` | `maintainer` | memory candidate | 401/403/404 |
| `aiko_unlink_project` | `maintainer` | both projects | 401/403/404 |
| `aiko_update_release_plan` | `maintainer` | plan, project | 401/403/404/409 |
| `aiko_update_settings` | `maintainer` / `instance-admin` | project or instance | 401/403/404 |
| `aiko_backup` | `instance-admin` | instance data | 401/403 |
| `aiko_doctor` | `instance-admin` | host installation | 401/403 |
| `aiko_init_project` | `local-only` | local project root | 403 in team mode |
| `aiko_open_ui` | `local-only` | local browser | 403 in team mode |
| `aiko_token` | `local-only` | local access token | 403 in team mode |

<!-- current-operations:end -->

## Planned relay surface

These operations do not exist yet. They are the contract STORY-46 adds for the relay; their exact
paths will be fixed when the first relay slice is implemented, and until then they are excluded from
the coverage check above.

| Operation | Class | Object | Note |
| --- | --- | --- | --- |
| `POST /api/v1/projects` | authenticated user becomes `owner` | new server project | server-side project creation; no local path |
| `GET /api/v1/me` | authenticated | Actor | serverId, apiVersion, capabilities |
| `POST /api/v1/devices` | authenticated device owner | device | enrollment; no local path |
| `POST /api/v1/projects/{}/mappings` | `maintainer` + device owner | server project, device | connect/map; explicit target |
| `GET /api/v1/projects/{}/sync/status` | `contributor` | `cardUid` set | pending push/pull/conflicts |
| `POST /api/v1/projects/{}/sync/pull` | `contributor` | `cardUid` set, revisions | pull server changes; conflicts reported |
| `POST /api/v1/projects/{}/sync/push` | `contributor` | `cardUid` set, revisions | push local changes; per-card results |
| `POST /api/v1/projects/{}/sync/conflicts/{}/resolve` | `maintainer` | `cardUid`, revision | explicit resolution |

## Local-only and admin-only summary

- Local-only: `/api/v1/fs/directories`, artifact/open, card diff, project Git, local agent configs,
  `aiko_init_project`, `aiko_open_ui`, `aiko_token`.
- Instance-admin: templates, `/api/v1/system/*`, agent installation, `aiko_backup`, `aiko_doctor`.
- Neither class is part of the public team API; in relay mode they move to a Connector job or an
  operator control plane.

## Maintaining this catalog

1. Add or remove a route/tool: update both language files in the same `current-operations` block.
2. Run the MCP specs; `PermissionCatalogSpecs` fails on a missing, extra or unparsable entry.
3. A changed class is a contract change: update `team-server-contracts.md` when the permission model
   itself changes, not only this table.
