# Независимые условия связей: исполняемый контракт

`Conditions` теперь исторический поддерживаемый формат. Актуальная визуальная настройка использует [OutgoingCount](outgoing-count-process-routes.md) и [просторную форму с prompt-фазами](stage-prompt-phases.md). Приведённый ниже JSON/исполняемый контракт Conditions не изменён; сохранённые определения/снимки не переводятся автоматически.

Исполняемый контракт ITR-012 принят и установлен. Редактор ITR-015 установлен UI-only публикацией без рестарта API; Chrome/HTTP/SQLite, применимые регрессии и post-deploy прошли. BSR-000352/000353 сняты отдельными согласованными итерациями.

## Явный переход по этапам

`routing: "Conditions"` выбирает новый формат **всего этапа**. Все его связи и адреса одобрений задаются вместе и сохраняются существующим атомарным `PUT /api/processes/{id}/source` с expectedRevision. У соседних этапов может пока оставаться прежний формат. Существующие определения/запуски автоматически не переводятся; техническое восстановление не вправе менять формат текущего этапа.

Без `routing` сохраняются прежние JSON, defaults и семантика `requiresCompletion`/`passed`/общего одобрения. Новые nullable legacy-поля нужны для отсутствия этих полей в новом wire format; их null не является новым видом связи. Смешанный набор полей или неизвестный формат отклоняются.

Пример нового workflow:

```json
{
  "routing": "Conditions",
  "transitions": [
    { "id": "publish", "label": "Опубликовать результат", "targetStageId": null,
      "condition": "Результат готов к публикации по проверенным требованиям", "requiresApproval": true },
    { "id": "implement", "label": "Продолжить работу", "targetStageId": "11111111-1111-1111-1111-111111111111",
      "condition": "Остаётся конкретная незавершённая работа", "requiresApproval": false }
  ],
  "fields": [],
  "actions": [
    { "id": "approve-publish", "label": "Одобрить публикацию этих документов", "isApproval": true,
      "approvalTransitionId": "publish" }
  ]
}
```

`targetStageId` должен быть этапом того же блока; null завершает процесс. Общего `requiresApproval` и `requiresCompletion` у нового формата нет. У каждой связи есть непустое текстовое условие (до 8000 символов) и собственный `requiresApproval`. Для каждой связи с одобрением нужно соответствующее configured action. Non-approval action не может указывать `approvalTransitionId`.

Условия — данные для оценки агентом/человеком, не DSL и не исполняемый код. Host проверяет выбранный ID, формат результата, обязательное одобрение и security gates; истинность произвольного текстового условия не доказывается кодом.

## Результат и одобрение

Выбор: `decision: { "reason": "Факты в пользу выбранного условия", "transitionId": "publish" }`, `repeatReason:null`. `passed` в новом формате запрещён. При ожидании нужен конкретный `userPrompt` и `transitionId:null`; вопрос/permission не завершает этап и не выдаёт одобрение.

Одобрение принимается только через доверенный `SubmitStageAction`: текущие run/execution/interaction, configured approval action для **этого** transition ID, актуальный набор версий документов. Одобрение другой связи, произвольное утверждение агента или новая редакция документа в самом advancing result не подходят. Существующие guards полей/версий/обязательного rule-review сохраняются. Новому workflow под обязательным rule-review нужна явная ITR-010 policy boundary; legacy protected set не вычисляется по отсутствующим старым flags.

## Границы доступности

Канонический агентский контракт — `src/TodoGraph.Api/OpenCode/ProcessRouteInstructions.cs`; до работы его получают author/coordinator/editor/executor, а также continuation/format/recovery пути. Он не выдаёт прав менять project/task policy.

### Актуальное редактирование графа

1. Выберите этап: под графом откроется просторная форма → «Исходящие связи» → «Перевести на новые связи».
2. При нескольких выходах заполните условие **каждого**; единственный выход станет безусловным с явным предупреждением об удалении старого Conditions-условия. Старый общий критерий остаётся контекстом, не gate, и не копируется в condition. Legacy одобрения выбираются явно; уже адресные Conditions approvals/selection сохраняются согласно выбору.
3. Отдельно подтвердите замену прежних правил выхода/общих одобрений. Обычные действия/поля сохраняются. Перевод действует только на общий черновик; текущие запуски остаются прежними.
4. Нажмите «Перевести этап в черновике». Результат — OutgoingCount, не новый Conditions. Далее выбирайте связь на графе: цель, собственное условие при нескольких выходах, флажок одобрения и дополнительные инструкции. Названия и типы success/rework не задаются; форма вне карточек и масштаба canvas.
5. Общими кнопками «Проверить»/«Сохранить граф» примените один атомарный draft. Пока перевод не завершён/не отменён, API save/validate не отправляется; изменения других элементов не теряют введённые условия.

Включение одобрения создаёт configured action для точного route ID. Правки чужой связи не трогают условие/одобрение соседней; custom labels/IDs существующих адресных кнопок сохраняются. Явное выключение одобрения или удаление связи убирает её адресные approving actions, не обычные действия/поля. Сохранение по-прежнему проходит canonical codec/domain checks; лимиты формы не обходятся.

Bounded legacy repeat и implicit next в другой блок не переводятся автоматически: UI показывает причину. Existing advanced inputs/actions и source editor не удалены. Последующий ручной режим этапа описан отдельно в [manual-process-routes.md](manual-process-routes.md); он не переинтерпретирует старые определения.

## Повтор проверок

Из `C:\Users\denis.aktuganov\Desktop\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId conditional-routes-manual-6f3d -Command 'dotnet run --project tests/ProcessConditionalRoutesSmoke -- --domain'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId conditional-routes-manual-6f3d -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ProcessConditionalRoutesSmoke -- --browser }'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId conditional-routes-manual-6f3d -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { node tests/ProcessConditionalRoutesSmoke/route-actions.cjs }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ProcessConditionalRoutesSmoke -- --editor-browser --browser }'
```

Первый сценарий — domain/codec/snapshots без БД, не замена второго. Второй использует настоящие source HTTP/SQLite и видимый развёрнутый Google Chrome. Скрипт: `C:\Users\denis.aktuganov\Desktop\boy-scout\tests\ProcessConditionalRoutesSmoke\browser.cjs`; evidence: `artifacts/process-conditional-routes/<id>`. Для установленных UI assets добавить в конец команды запуска теста `http://127.0.0.1:5207`, backend останется изолированным.

Третий сценарий проверяет явный inline opt-in и сохранение графа; browser script: `C:\Users\denis.aktuganov\Desktop\boy-scout\tests\ProcessConditionalRoutesSmoke\editor-browser.cjs`. Учитывает pending/cancel/navigation, replace-approval confirmation, пустые условия, confirmed Delete/layout, 503/409 draft retention, одну успешную revision, reload, actual new run и сохранность старого snapshot; физическое узкое окно560x920, computed16px и hit-test контролов, без подмены Chrome/viewport.

Read-only проверка работающего установленного редактора (без подмены backend):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId conditional-routes-manual-6f3d -Command 'node tests/ProcessConditionalRoutesSmoke/installed-editor.cjs'
```

Скрипт `C:\Users\denis.aktuganov\Desktop\boy-scout\tests\ProcessConditionalRoutesSmoke\installed-editor.cjs` открывает реальный поддержанный legacy stage, проверяет пустые поля явной конверсии, локальный ввод и отмену. Все browser API-записи запрещены; saved definition/versions сравниваются до/после. Не применять конверсию и не запускать рабочие задачи ради проверки. Evidence `artifacts/process-conditional-routes/installed-editor-<timestamp>`.

Диагностика EF без записи/подавления предупреждений: тот же runner с `--model-diff`. Его успешный результат не означает прохождение миграции или функциональных проверок.

Live read-only проверка установленного conditional source API:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId conditional-routes-manual-6f3d -Command 'node tests/ProcessConditionalRoutesSmoke/installed-validation.cjs'
```

Она меняет workflow одного этапа только в памяти и вызывает `/source/validate`: ожидаются 204 для корректного нового формата и 400 для пустого условия/смешанного legacy flag. Определение/журнал не сохраняются, задачи/LLM не запускаются.

Ограничения проверки: ITR103WorkflowSmoke не пройден (старый browser fixture использует headless Edge, BSR-000304; не запускался), ITR102CriteriaStorageSmoke не пройден (исторический SQLite Down/DropColumnOperation, известный класс BSR-000295). Семь старых snapshot hash форматов проверены ITR101, а новые/старые JSON и actual persistence — целевым runner. Отдельная UI-находка BSR-000355: легенда перекрывает часть неизменённой подсказки footer раскрытого редактора на узком окне; текст самого условия доступен через bounded scroll. Эти соседние дефекты не исправлялись данным срезом.
