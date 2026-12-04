# Права Team API

Как классифицируется каждый текущий REST-маршрут и MCP-инструмент для relay-модели из
`team-server-contracts.md`. Это контракт, а не реализация: колонки говорят, какой класс прав потребуется,
когда relay появится, и как сервер ведёт себя сегодня.

Классы: `viewer`, `contributor`, `maintainer`, `owner`, `instance-admin`, `local-only`. Любой MCP-вызов
дополнительно требует grant агента и Actor; grant никогда не превышает текущих прав спонсора.
Коды отказа: **401** без идентичности, **403** для видимого объекта с запрещённым действием, **404** для
отсутствующего или невидимого объекта (приватный проект не раскрывается через 403).

Блок между маркерами `current-operations` сверяется с `src/Aiko.Server/Endpoints` и
`src/Aiko.Server/Mcp` спеком `PermissionCatalogSpecs`; держите его точно в синхроне с кодом.
Relay-поверхность после блока — планируемая и на существование не проверяется.

## Текущие операции

<!-- current-operations:start -->

### Проекты, настройки и аналитика

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/projects` | GET | `viewer` | список memberships | 401 |
| `/api/v1/projects/initialize` | POST | `local-only` | локальный корень проекта | 403 в team-режиме |
| `/api/v1/projects/{}` | GET, DELETE | `viewer` / `owner` | проект | 401/403/404 |
| `/api/v1/projects/{}/activity` | GET | `viewer` | проект | 401/403/404 |
| `/api/v1/projects/{}/analytics` | GET | `viewer` | проект | 401/403/404 |
| `/api/v1/projects/{}/apply-template` | POST | `maintainer` | проект, шаблон | 401/403/404 |
| `/api/v1/projects/{}/board` | GET | `viewer` | проект | 401/403/404 |
| `/api/v1/projects/{}/reindex` | POST | `maintainer` | проект | 401/403/404 |
| `/api/v1/projects/{}/settings` | GET, PUT | `viewer` / `maintainer` | проект | 401/403/404 |
| `/api/v1/projects/{}/settings/document` | GET, PUT | `viewer` / `maintainer` | проект | 401/403/404 |
| `/api/v1/settings/user` | GET, PUT | `viewer` / `instance-admin` | настройки установки | 401/403/404 |

### Карточки, артефакты и обсуждение

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/cards` | POST | `contributor` | проект, карточка | 401/403/404 |
| `/api/v1/projects/{}/cards/{}` | PUT | `contributor` | карточка, revision | 401/403/404/409 |
| `/api/v1/projects/{}/cards/archive-finished` | POST | `maintainer` | проект | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/archive` | PUT | `contributor` | карточка, revision | 401/403/404/409 |
| `/api/v1/projects/{}/cards/{}/artifact` | GET, PUT | `viewer` / `contributor` | карточка, артефакт | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/artifact/download` | GET | `viewer` | карточка, артефакт | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/artifact/import` | POST | `contributor` | карточка, артефакт | 401/403/404/409 |
| `/api/v1/projects/{}/cards/{}/artifact/open` | POST | `local-only` | локальный файловый менеджер/редактор | 403 в team-режиме |
| `/api/v1/projects/{}/cards/{}/artifacts` | GET | `viewer` | карточка | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/diff` | GET | `local-only` | локальный workspace | 403 в team-режиме |
| `/api/v1/projects/{}/cards/{}/discussion` | GET, POST | `viewer` / `contributor` | карточка | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/estimate` | POST | `contributor` | карточка, revision | 401/403/404/409 |
| `/api/v1/projects/{}/cards/{}/release` | GET | `viewer` | карточка, релиз | 401/403/404 |
| `/api/v1/projects/{}/cards/{}/stage` | PUT | `contributor` | карточка, этап, revision | 401/403/404/409 |
| `/api/v1/projects/{}/relations/{}` | DELETE | `contributor` | связь, проект | 401/403/404 |

### Executions и команды

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/cards/{}/executions` | GET, POST | `viewer` / `contributor` | карточка, execution | 401/403/404 |
| `/api/v1/projects/{}/executions/{}` | GET | `viewer` | проект execution | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/cancel` | POST | `contributor` | execution, попытка | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/commit-approval` | POST | `maintainer` | execution, human approval | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/complete` | POST | `contributor` | execution, попытка | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/handoff` | POST | `contributor` | execution, попытка | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/launch` | POST | `contributor` | execution, попытка | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/log` | GET | `viewer` | проект execution | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/pause` | POST | `contributor` | execution, попытка | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/resume` | POST | `contributor` | execution, попытка | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/scope-expansion` | POST | `contributor` | execution, scope карточки | 401/403/404 |
| `/api/v1/projects/{}/executions/{}/scope-response` | POST | `maintainer` | execution, human approval | 401/403/404 |
| `/api/v1/projects/{}/commands` | GET, POST | `viewer` / `contributor` | проект, команда | 401/403/404 |
| `/api/v1/projects/{}/commands/{}` | GET | `viewer` | проект команды | 401/403/404 |
| `/api/v1/projects/{}/commands/{}/cancel` | POST | `contributor` | команда, владелец команды | 401/403/404 |
| `/api/v1/projects/{}/commands/{}/claim` | POST | `contributor` | команда, grant агента | 401/403/404 |
| `/api/v1/projects/{}/commands/{}/complete` | POST | `contributor` | команда, grant агента | 401/403/404 |
| `/api/v1/projects/{}/commands/{}/fail` | POST | `contributor` | команда, grant агента | 401/403/404 |

### События и активность

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/activity` | GET | `viewer` | доступные проекты | 401 |
| `/api/v1/projects/{}/events` | GET | `viewer` | проект, сессия | 401/403/404 |
| `/api/v1/projects/{}/events/history` | GET | `viewer` | проект | 401/403/404 |

### Память

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/memory` | GET | `viewer` | память проекта | 401/403/404 |
| `/api/v1/projects/{}/memory/document` | GET, PUT, DELETE | `viewer` / `maintainer` | память проекта, revision | 401/403/404/409 |
| `/api/v1/projects/{}/memory/search` | GET | `viewer` | доступные проекты | 401/403/404 |

### Связи и связанная работа

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/links` | GET | `viewer` | оба проекта | 401/403/404 |
| `/api/v1/projects/{}/links/{}` | PUT, DELETE | `maintainer` | связь, оба проекта | 401/403/404 |

### Релизы

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/release` | GET | `viewer` | проект | 401/403/404 |
| `/api/v1/projects/{}/release-plan` | GET | `viewer` | проект | 401/403/404 |
| `/api/v1/projects/{}/release-plan/{}` | DELETE | `maintainer` | план, проект | 401/403/404 |
| `/api/v1/projects/{}/releases` | GET | `viewer` | проект | 401/403/404 |
| `/api/v1/projects/{}/releases/{}` | GET | `viewer` | релиз, проект | 401/403/404 |

### Workflows

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/projects/{}/workflows` | POST | `maintainer` | проект, workflow | 401/403/404 |
| `/api/v1/projects/{}/workflows/{}` | PUT, DELETE | `maintainer` | workflow, revision | 401/403/404/409 |
| `/api/v1/projects/{}/workflows/{}/rename` | POST | `maintainer` | workflow, карточки | 401/403/404 |

### Агенты и установка (локально или оператор)

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/agents` | GET | `local-only` | локальное обнаружение адаптеров | 403 в team-режиме |
| `/api/v1/agents/claude-code/launch-probe` | GET | `local-only` | локальная проверка CLI Claude Code | 403 в team-режиме |
| `/api/v1/agents/{}/installation` | POST, DELETE | `instance-admin` | установка на хосте | 401/403 |
| `/api/v1/agent-configs` | GET | `local-only` | локальные конфиги агентов | 403 в team-режиме |
| `/api/v1/agent-configs/{}` | PUT | `local-only` | локальный конфиг агента | 403 в team-режиме |
| `/api/v1/projects/{}/agent-configs` | GET | `local-only` | локальные конфиги проекта | 403 в team-режиме |
| `/api/v1/projects/{}/agent-configs/{}` | PUT | `local-only` | локальный конфиг проекта | 403 в team-режиме |
| `/api/v1/projects/{}/agent-route` | POST | `maintainer` | маршрутизация проекта | 401/403/404 |
| `/api/v1/projects/{}/installation` | GET, POST | `instance-admin` | установка на хосте, проект | 401/403/404 |
| `/api/v1/projects/{}/installation-plan` | POST | `instance-admin` | установка на хосте, проект | 401/403/404 |
| `/api/v1/projects/{}/uninstallation` | POST | `instance-admin` | установка на хосте, проект | 401/403/404 |
| `/api/v1/projects/{}/uninstallation-plan` | POST | `instance-admin` | установка на хосте, проект | 401/403/404 |

### Локальная файловая система и Git

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/fs/directories` | GET | `local-only` | локальная файловая система | 403 в team-режиме |
| `/api/v1/projects/{}/git` | GET | `local-only` | локальный workspace | 403 в team-режиме |

### Шаблоны и система

| Операция | Методы | Класс | Объект | Отказ |
| --- | --- | --- | --- | --- |
| `/api/v1/templates` | GET, POST | `instance-admin` | шаблоны установки | 401/403 |
| `/api/v1/templates/{}` | GET, PUT, DELETE | `instance-admin` | шаблон | 401/403/404 |
| `/api/v1/templates/{}/export` | POST | `instance-admin` | шаблон | 401/403/404 |
| `/api/v1/templates/{}/settings` | PUT | `instance-admin` | настройки шаблона | 401/403/404 |
| `/api/v1/templates/{}/workflows` | POST | `instance-admin` | workflows шаблона | 401/403/404 |
| `/api/v1/templates/{}/workflows/{}` | PUT, DELETE | `instance-admin` | workflow шаблона | 401/403/404 |
| `/api/v1/templates/from-project` | POST | `owner` | исходный проект, шаблоны установки | 401/403/404 |
| `/api/v1/templates/import` | POST | `instance-admin` | шаблоны установки | 401/403 |
| `/api/v1/system` | GET | `instance-admin` | диагностика хоста | 401/403 |
| `/api/v1/system/diagnostics` | GET | `instance-admin` | диагностика хоста | 401/403 |
| `/api/v1/system/shutdown` | POST | `instance-admin` | control plane хоста | 401/403 |

### MCP-инструменты

Любой инструмент также требует grant агента; класс ниже — право, которое спонсор должен уметь
делегировать для проекта инструмента.

| Инструмент | Класс | Объект | Отказ |
| --- | --- | --- | --- |
| `aiko_get_card` | `viewer` | проект карточки | 401/403/404 |
| `aiko_get_card_artifact` | `viewer` | карточка, артефакт | 401/403/404 |
| `aiko_list_board` | `viewer` | проект | 401/403/404 |
| `aiko_list_cards` | `viewer` | проект | 401/403/404 |
| `aiko_list_comments` | `viewer` | карточка | 401/403/404 |
| `aiko_list_commands` | `viewer` | проект | 401/403/404 |
| `aiko_list_linked_work` | `viewer` | оба проекта | 401/403/404 |
| `aiko_list_links` | `viewer` | оба проекта | 401/403/404 |
| `aiko_list_projects` | `viewer` | memberships | 401 |
| `aiko_list_release_plans` | `viewer` | проект | 401/403/404 |
| `aiko_list_releases` | `viewer` | проект | 401/403/404 |
| `aiko_list_work_queue` | `viewer` | доступные проекты | 401 |
| `aiko_search_memory` | `viewer` | доступные проекты | 401/403/404 |
| `aiko_get_settings` | `viewer` / `instance-admin` | проект или установка | 401/403/404 |
| `aiko_verify_project` | `viewer` | проект | 401/403/404 |
| `aiko_list_memory_candidates` | `maintainer` | память проекта | 401/403/404 |
| `aiko_list_templates` | `instance-admin` | шаблоны установки | 401/403 |
| `aiko_add_comment` | `contributor` | карточка | 401/403/404 |
| `aiko_archive_card` | `contributor` | карточка, revision | 401/403/404/409 |
| `aiko_claim_command` | `contributor` | команда, grant агента | 401/403/404 |
| `aiko_complete_stage` | `contributor` | execution, попытка | 401/403/404 |
| `aiko_create_card` | `contributor` | проект | 401/403/404 |
| `aiko_create_card_in_project` | `contributor` | оба проекта, policy | 401/403/404 |
| `aiko_estimate_card` | `contributor` | карточка, revision | 401/403/404/409 |
| `aiko_finish_command` | `contributor` | команда, grant агента | 401/403/404 |
| `aiko_handoff_execution` | `contributor` | execution, попытка | 401/403/404 |
| `aiko_link_cards` | `contributor` | проекты обеих карточек | 401/403/404 |
| `aiko_move_card` | `contributor` | карточка, revision | 401/403/404/409 |
| `aiko_pause_execution` | `contributor` | execution, попытка | 401/403/404 |
| `aiko_propose_memory` | `contributor` | кандидат памяти проекта | 401/403/404 |
| `aiko_report_agent_state` | `contributor` | execution, попытка | 401/403/404 |
| `aiko_report_commit` | `contributor` | execution, проект | 401/403/404 |
| `aiko_report_progress` | `contributor` | execution, попытка | 401/403/404 |
| `aiko_restore_card` | `contributor` | карточка, revision | 401/403/404/409 |
| `aiko_resume_execution` | `contributor` | execution, попытка | 401/403/404 |
| `aiko_save_card_artifact` | `contributor` | карточка, артефакт | 401/403/404 |
| `aiko_start_stage` | `contributor` | карточка, этап, блокировки | 401/403/404 |
| `aiko_start_linked_stage` | `contributor` | оба проекта, связь, policy | 401/403/404 |
| `aiko_store_memory` | `contributor` | память проекта | 401/403/404 |
| `aiko_take_card` | `contributor` | доступные проекты | 401/403/404 |
| `aiko_unlink_cards` | `contributor` | связь, оба проекта | 401/403/404 |
| `aiko_update_card` | `contributor` | карточка, revision | 401/403/404/409 |
| `aiko_close_release_plan` | `maintainer` | план, проект | 401/403/404 |
| `aiko_delete_release_plan` | `maintainer` | план, проект | 401/403/404 |
| `aiko_link_project` | `maintainer` | оба проекта | 401/403/404 |
| `aiko_record_release` | `maintainer` | релиз, проект | 401/403/404 |
| `aiko_reindex` | `maintainer` | проект | 401/403/404 |
| `aiko_resolve_memory_candidate` | `maintainer` | кандидат памяти | 401/403/404 |
| `aiko_unlink_project` | `maintainer` | оба проекта | 401/403/404 |
| `aiko_update_release_plan` | `maintainer` | план, проект | 401/403/404/409 |
| `aiko_update_settings` | `maintainer` / `instance-admin` | проект или установка | 401/403/404 |
| `aiko_backup` | `instance-admin` | данные установки | 401/403 |
| `aiko_doctor` | `instance-admin` | установка на хосте | 401/403 |
| `aiko_init_project` | `local-only` | локальный корень проекта | 403 в team-режиме |
| `aiko_open_ui` | `local-only` | локальный браузер | 403 в team-режиме |
| `aiko_token` | `local-only` | локальный access token | 403 в team-режиме |

<!-- current-operations:end -->

## Планируемая relay-поверхность

Эти операции ещё не существуют. Это контракт, который STORY-46 добавляет для relay; точные пути будут
закреплены при реализации первого relay-среза, а до тех пор они исключены из проверки покрытия выше.

| Операция | Класс | Объект | Примечание |
| --- | --- | --- | --- |
| `POST /api/v1/projects` | аутентифицированный пользователь становится `owner` | новый серверный проект | создание на сервере; локальный путь не передаётся |
| `GET /api/v1/me` | аутентифицированный | Actor | serverId, apiVersion, capabilities |
| `POST /api/v1/devices` | владелец устройства | устройство | enrollment; без локального пути |
| `POST /api/v1/projects/{}/mappings` | `maintainer` + владелец устройства | серверный проект, устройство | connect/map; цель явная |
| `GET /api/v1/projects/{}/sync/status` | `contributor` | набор `cardUid` | pending push/pull/conflicts |
| `POST /api/v1/projects/{}/sync/pull` | `contributor` | `cardUid`, revisions | pull серверных изменений; конфликты сообщаются |
| `POST /api/v1/projects/{}/sync/push` | `contributor` | `cardUid`, revisions | push локальных изменений; результат по карточкам |
| `POST /api/v1/projects/{}/sync/conflicts/{}/resolve` | `maintainer` | `cardUid`, revision | явное разрешение |

## Итог по local-only и admin-only

- Local-only: `/api/v1/fs/directories`, artifact/open, diff карточки, Git проекта, локальные конфиги
  агентов, `aiko_init_project`, `aiko_open_ui`, `aiko_token`.
- Instance-admin: шаблоны, `/api/v1/system/*`, установка агентов, `aiko_backup`, `aiko_doctor`.
- Ни один из этих классов не входит в public team API; в relay-режиме они переходят в job Connector или
  operator control plane.

## Как поддерживать каталог

1. Добавили/убрали маршрут или инструмент — обновите оба языковых файла в одном блоке
   `current-operations`.
2. Запустите MCP-спеки; `PermissionCatalogSpecs` упадёт на пропущенной, лишней или неразбираемой записи.
3. Изменение класса — изменение контракта: обновляйте `team-server-contracts.md`, когда меняется сама
   модель прав, а не только эта таблица.
