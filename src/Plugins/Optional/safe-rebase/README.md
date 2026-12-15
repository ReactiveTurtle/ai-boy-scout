# Безопасный rebase — исходники в разработке

Владелец: TodoGraph. Общий optional-пакет `safe-rebase`, ABI v1, .NET 10,
explicit `isolated-v1`, экспорт `assignment-guard`.
**Не готов к установке или использованию на рабочих ветках.**
Написанный код и объявленные проверки ниже не являются подтверждённым runtime PASS.
Разработка не разрешает установку, активацию или Git-действия над пользовательскими ветками.

## Назначение и пользовательский путь

Детерминированный C#-сценарий `SafeRebaseScript.cs` переносит правила глобального
`C:\Users\denis.aktuganov\.config\opencode\skills\safe-rebase\SKILL.md`.
Skill повторно прочитан в текущем поручении. Специфика ServiceManagement не зашита
в общий пакет: он читает `AGENTS.md`, `.gear/START.md`, `docs/development/rules.md`
выбранного проекта/worktree и не выдаёт их требования за полученные разрешения.
Новые библиотеки не добавлены: используются native Git через PluginSupport,
framework, ModuleContracts и штатный Lit/AI-profile SDK.

1. Вкладка **Безопасный rebase** в worktree: описание и стандартный AI-профиль.
   Точка `worktree.tab` подтверждена текущим runtime-каталогом; сам пакет там отсутствует.
2. Зарегистрированная read-only сессия SessionManagement готовит план либо вопрос.
   Произвольные команды модели не выполняются, чужой SessionManagement не дублируется.
3. Человек отдельно подтверждает worktree, ref/SHA, старую базу и при необходимости
   запуск исполнителя конфликтов. Подготовка плана не разрешает rebase.
4. Сценарий повторяет проверки чистоты, tracking, refs, правил и ancestry;
   создаёт backup ref и выполняет ограниченный `rebase --onto`.
5. Конфликт передаётся через `IPluginApprovedAssignments` со стабильным guard contract,
   закреплёнными путями/коммитом/профилем. Агенту запрещены stage/commit/rebase/push.
   Для продолжения нужны адресный отчёт `result.outcome=Completed`, неизменный index,
   изменения вне разрешённых tracked-путей и повторная проверка текстовых файлов.
6. Итоговые HEAD, tracking, количество собственных коммитов и range-diff проверяются
   отдельно. `ReviewRequired` не доказывает сохранения поведения. Последующее завершение
   по отчёту человека явно помечено человеческим; автоматического полного gate нет.

Вопрос/причина остановки видны прямо во вкладке, в том числе до публикации AInbox.
Ответ направляется в то же обращение AInbox через `IInboxTextRequests.GetAsync/ReplyAsync`
либо `IInboxChoiceRequests`, а не превращается в локальное разрешение.
При неизвестном исходе отправки сохраняются RequestId/payload; повтор только наблюдает
исходное обращение, не отправляет ответ заново. Другой канал не перезаписывается.
Для choice доступны сверка, отсрочка и отмена автоматизации без `rebase --abort`.
Недоступный адаптер объясняется на месте; текст/отчёт/ответ сохраняются по адресу операции.

## Изменения текущего среза

- Сохранены уже имевшиеся isolated manifest, JSON context и отдельная scoped guard-регистрация.
- Анонимные planning/conflict DTO заменены типизированными generation-local JSON metadata.
  HTTP использует `FromServices`, `HttpContext` и plugin-owned JSON/IResult.
- Перед rebase проверяются ignored collisions с новой базой и **промежуточными**
  добавлениями/удалениями/переименованиями переносимых коммитов. Непересекающиеся
  ignored-файлы не удаляются и не добавляются в index.
- Перед handover/continue отклоняются binary/control bytes, invalid UTF-8,
  symlink/submodule modes и файлы/blob больше1МиБ. Отсутствие markers само по себе
  не разрешает binary conflict. Текст читается strict UTF-8, без замены байтов.
- Внешний fingerprint учитывает и staged-only изменения; конфликтный index
  закрепляется отдельно. Старый конфликт без такого evidence автоматически не продолжается.
- Одного состояния assignment `Completed` недостаточно: проверяются id/RequestId,
  `result.outcome`, непустые summary/evidence. Blocked не становится разрешением continue.
- Error path не публикует вопросы от выключенного пакета; при неизвестной публикации
  сохраняет исходные phase/ExternalId, не подменяет вопрос новым обращением.
- UI отменяет устаревшие GET при смене контекста/unmount, не мигает первичным loader
  при polling, сохраняет последний успешный результат/время и отдельно показывает ошибку.
  Capability/list чтения независимы. Основные настройки и решения не спрятаны в details.
- Расширен `/checks`: чистые проверки плана/путей/коллизий/бинарных данных,
  отчётов исполнителя и journal roundtrip. Это source checks, не тест реального rebase.

## Проверки и реальные ограничения

Исторические ошибки verifier AI-picker не являются результатом проверки текущего снимка.
Предыдущая проверка `66a5c9cd-f482-4c84-980b-8d6b5e9b7052` в истории имела только
Pending/Queued, а поручение было отменено; она не перезапускается автоматически.
Для изменённого снимка требуется отдельный свежий `plugin_verify`.

`workshop.checks.json` объявляет GET assertions валидаторов и read-only capability
проекции с единственным разрешённым fixture-project
`11111111-1111-1111-1111-111111111111`. Прежние assertions, предполагавшие отсутствие
SessionManagement в startup-fixture, не подходят текущему private host: наличие
imports не следует объявлять ошибкой. Проверка реальной недоступности/отключения
остаётся обязанностью отдельной интеграционной fixture, не изображается пройденной.

Dedicated `assignment-guard-v1` существует, но не умеет заполнять business journal
и native Git-состояние. Наш guard допускает работу только для реального записанного,
подтверждённого конфликта и своего rebase. Нельзя придумать synthetic Allowed case,
добавить test-only bypass или убрать export ради PASS. До поддержанного fixture,
проверяющего этот путь, обычный verifier может дать только compilation/Partial/Blocked.
Успех UI compilation не является Chrome/business E2E или шестью collection checks.

До готовности необходимо:

- Проверить компиляцию текущего снимка; исправлять настоящую диагностику и повторять проверку.
- Actual isolated fixture: обычный/dependent --onto, несколько конфликтных циклов,
  ignored collision/encoding/markers, tracking/refs/permissions changes, non-conflict
  Git failure, lost response/restart на каждом intent, Stop/disable и отсутствие дублей.
- Проверить фактическую передачу guard/planning instructions перед input и recovery,
  SessionManagement cleanup и реальный результат исполнителя; pure checks этого не доказывают.
- Operational AInbox: local/external reply race, неизвестная отправка, отказ/отсрочка/
  отмена, восстановление адаптера. Отдельно проверить закрытие text-вопроса при отмене
  подготовки и сверку неуспешного Resolve после уже применённого ответа.
- Проверить полноту защиты ignored-данных и внешних edits во время handover, гонки
  native Git/index между проверками и записью, hooks/signing и необычные encodings/modes.
- Видимый Chrome: основной путь, независимые loading/error/retry, long paths,
  wide/narrow, клавиатура/focus, inactive/context changes и поздние ответы.
  В этой мастерской нет разрешённого браузерного инструмента: screenshots и browser
  replay пока отсутствуют. Генератор ChatGPT «Улучши UI» также недоступен и не вызывался.

Merge commits, reconstruction отменённых/reverted изменений и неоднозначная старая база
требуют отдельного плана. Нет fetch/push, смены ветки/tracking, auto-stash/reset,
автоматического ours/theirs/skip/abort или удаления данных.
Неизвестный исход update-ref/start/add/continue не разрешает повтор команды.
Данные журнала находятся отдельно от заменяемого кода. Ядро/Host/Shared и реестр
исходных проектов этим поручением не менялись; сторонние пакеты не устанавливались.
