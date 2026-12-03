# Контракты общего сервера

Статус: **предложение контракта**, а не реализованная возможность. Local-режим не меняется; ничто в
этом документе не обещает, что team-режим выйдет в текущем релизе. Источник: артефакты карточек
`EPIC-10/analysis.md` и `STORY-46/analysis.md`.

Этот ADR фиксирует термины, общие для общего сервера, PWA и локального клиента, чтобы задачи реализации
и каталог прав (`docs/ru/team-api-permissions.md`) говорили на одном языке.

## 1. Область действия

Входит: режимы, границы компонентов, идентичность, граница доступа проекта, совместимость API, новые
DTO и классы операций, которые распределяет каталог прав.

Не входит: федерация нескольких серверов, редактирование через CRDT, двусторонняя offline-синхронизация,
организации и биллинг, автоматический запуск агентов (EPIC-9). Первая поставка — self-hosted сервер для
одной команды, PostgreSQL и внешний OIDC issuer.

## 2. Режимы

| Режим | Хранилище | Идентичность | Транспорт | Authority |
| --- | --- | --- | --- | --- |
| Local (сегодня) | файлы `.aiko` + SQLite | один bearer token, локальный cookie | loopback HTTP | локальный демон |
| Team | PostgreSQL | OIDC-пользователь + сессии, grants агентов | HTTPS через reverse proxy | общий сервер |

- Режим выбирается явно (`Aiko:Mode=Local|Team`). Автоматического fallback нет: team-сервер, который
  не может связаться с PostgreSQL или issuer, не стартует как локальный.
- У проекта в каждый момент ровно один writer authority: либо локальный демон, либо общий сервер.
  Одновременная запись в оба режима не поддерживается.
- Local-режим сохраняет файл + SQLite и loopback-модель безопасности. В team-режиме запрещены legacy
  master token и `AIKO_INSECURE`.

## 3. Границы компонентов

| Компонент | Владеет | Не владеет |
| --- | --- | --- |
| Domain | карточки, workflow, оценка, связи — чистые правила, без I/O | идентичностью, хранилищем, транспортом |
| Application | use cases, `Actor`, `ProjectAccess`, транзакционные порты | HTTP, cookie, SQL, процессами |
| Server | транспорт REST/MCP, вход через OIDC, сессионные cookie, authorization middleware, SSE | локальными путями машины пользователя |
| PWA | статический клиент, same-origin вызовы, bootstrap capabilities, приватные ключи состояния | токенами в `localStorage`, серверными секретами |
| CLI / stdio | профили серверов, credentials из OS store, HTTP MCP | переиспользованием токена локального демона на другом хосте |
| Connector | enrollment устройства, workspace bindings, локальный Git, редактор и файловые операции | ACL проекта, чужими workspace |

- Domain остаётся без идентичности. Авторизация вычисляется в Application по `Actor`, которого разрешил
  транспорт.
- Доска — проекция проекта, а не граница доступа. Граница — `projectId`; `slug` — изменяемый alias.
- Абсолютный локальный путь workspace принадлежит `WorkspaceBinding` (Connector) и никогда не попадает
  в общий DTO.

## 4. Идентичность и Actor

Каждый запрос выполняется ровно от одного `Actor`:

```csharp
public enum ActorKind { User, Agent, Service, System }

public sealed record Actor(
    ActorKind Kind,
    string Id,             // внутренний id Aiko, не issuer/sub и не adapter id
    string? SponsorId,     // agent: пользователь, выдавший grant; service: владелец
    ProjectRole Role,
    IReadOnlySet<string> Capabilities);
```

Правила:

- `author`, `agentAdapterId` и `userConfirmed` в аргументах инструмента — **метки, заявленные вызывающим**,
  а не доказательство личности. Сервер берёт Actor из проверенной сессии или токена.
- `userConfirmed=true` от агента никогда не заменяет human approval для scope, commit, memory и
  cross-project записи.
- Агент не может одобрять собственный запрос, менять ACL или выдавать себе capabilities.
- Права проверяются в Application до мутации и повторно внутри транзакции. Скрытая кнопка в PWA — не
  проверка.
- Операции execution, command и artifact проверяют фактический `projectId`, `cardId`, `executionId` и
  владельца — случайный UUID не является разрешением.
- Отзыв membership, сессии или устройства прекращает последующие чтения, записи и события; replay
  результата идемпотентности тоже сверяется с текущими правами.

Классы ролей:

| Класс | Типичный носитель |
| --- | --- |
| Viewer | читает проект, доску, историю, артефакты |
| Contributor | пишет карточки, комментарии, артефакты; запускает/ставит на паузу в рамках политик |
| Maintainer | workflow, оценка, связи, настройки проекта, human approvals |
| Owner | memberships, передача владения, export, удаление проекта |

## 5. Граница проекта и локальные пути

- `projectId` генерируется один раз и не меняется. Идентификаторы карточек, связи и события привязаны к
  нему.
- `slug`/handle — читаемый alias в URL и MCP-эндпоинтах. Любой lookup сначала разрешает alias в
  canonical id и только потом проверяет права.
- Связанный проект читается только при доступе к обеим сторонам. Нет доступа — 404, а не 403; видимый
  ресурс с запрещённым действием — 403; нет идентичности — 401.
- `WorkspaceBinding` связывает `(server, device, projectId, workspaceId)` с локальным каталогом. Сервер
  никогда не выводит путь с чужой машины; Connector сообщает только разрешённые устройством capabilities.
- Списки, связанные очереди, поиск, аналитика, история событий и export фильтруются теми же правилами,
  что и чтение одного объекта.

## 6. Совместимость API и коды ошибок

- `/api/v1` сохраняется там, где контракт не меняется. Несовместимые DTO получают явную новую версию
  или переходный endpoint; сервер не игнорирует молча неизвестные поля другого контракта.
- `GET /api/v1/me` возвращает `serverId`, `apiVersion` и `capabilities`. Клиент, которому не хватает
  capability, показывает обновление и не пишет неизвестный JSON.
- Мутации, меняющие revision, требуют `expectedRevision` или `If-Match`; отсутствие precondition — 428,
  конфликт revision — 409, неудачный HTTP precondition — 412. Все три несут один `ConflictDto` с
  актуальной revision и без чужих данных.
- Идемпотентность: `actorId + projectId + операция + requestId` плюс hash payload. Тот же ключ и payload
  возвращают тот же результат; другой payload — конфликт. Запись результата входит в ту же транзакцию,
  что и бизнес-изменение.
- События доставляются at-least-once. Порядок задают sequence и epoch; разрыв или смена epoch означают
  перечитывание snapshot. SSE защищён membership и сессией и закрывается при отзыве.

## 7. Контракты DTO

Source-generated JSON, camelCase. Это черновики; TASK-415 связывает с ними операции, а первый team-срез
может добавить поля.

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

Правила:

- `ProjectDto` никогда не содержит `rootPath`. Путь существует только в `WorkspaceBindingDto` у Connector.
- `MeDto.Capabilities` — пересечение возможностей сервера и grants актора.
- `ConflictDto` общий для 409, 412 и 428 и не раскрывает данные другого проекта.
- Ни один DTO не несёт credentials, master tokens, машинную диагностику или приватный промпт другого
  пользователя.
- Вложенные объекты сохраняют `projectId`; `cardId` уникален в пределах проекта.
- Markdown хранится с версиями и ограничениями размера; бинарное object storage откладывается.

## 8. Классы прав

Полный каталог — TASK-415. Операции входят в один из классов:

| Класс | Значение |
| --- | --- |
| `viewer` | чтение доступного проекта |
| `contributor` | карточки, комментарии, артефакты; ручное управление execution в рамках политик |
| `maintainer` | workflow, оценка, связи, настройки проекта, human approval |
| `owner` | memberships, передача владения, export, удаление проекта |
| `instance-admin` | диагностика установки, шаблоны, update/shutdown |
| `local-only` | файловая система, открытие редактора, локальный Git, установка и удаление |
| `agent` | MCP-операции, ограниченные grant актора и политиками обоих проектов |

## 9. Local-only и admin-only операции

Не входят в public team API:

- `/api/v1/fs/directories`, `/api/v1/projects/{id}/cards/{cardId}/artifact/open`;
- `/api/v1/projects/{id}/git`, endpoints установки и удаления;
- `/api/v1/system/shutdown`, `/api/v1/system/diagnostics`, endpoints установки агентов;
- шаблоны и глобальные настройки, которые меняет только instance administrator.

В team-режиме их заменяют job Connector или административный control plane, но не endpoint обычного
участника проекта. Роль в проекте никогда не даёт OS-операции на чужой машине.

## 10. Чек-лист реализации

1. Добавить `Actor` и `ProjectAccess` в Application; транспорт не меняет их значения.
2. Добавить `Me`, capabilities и согласование версий в API до того, как начнёт действовать первая строка
   каталога прав.
3. Local-режим оставить за теми же контрактами Application; не разветвлять use cases по режимам.
4. Каждая мутация проверяет `projectId` и revision объекта, а не только route.
5. Выпустить каталог прав (TASK-415) вместе с первым team-срезом и держать его под спеком.
6. Провести спайк совместимости (TASK-416) до выбора AOT; при необходимости использовать JIT team-host.

## Ссылки

- EPIC-10 analysis — архитектурное предложение, артефакт карточки `EPIC-10/analysis.md`.
- STORY-46 analysis — решения по контрактам и результат спайка, артефакт карточки `STORY-46/analysis.md`.
- Каталог прав — `team-api-permissions.md` в этом каталоге (TASK-415).
