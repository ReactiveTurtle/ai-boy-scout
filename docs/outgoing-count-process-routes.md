# Связи по числу выходов

Исполняемые срезы связей и [промптов этапа](stage-prompt-phases.md) установлены21.11.2026 на `http://127.0.0.1:5207` и приняты пользователем. Просторный редактор также принят, установлен и проверен post-deploy: published UI assets/изолированный HTTP/SQLite backend/Chrome wide-narrow и рабочий редактор без сохранения данных.

## Явный перевод этапа

Новый workflow `routing: "OutgoingCount"` выбирается **для одного этапа целиком**. Остальные этапы, версии и исторические снимки запусков сохраняют прежнюю семантику. Перевод не выполняется фоновым обновлением или техническим восстановлением задачи.

Перевод/настройка доступны через канонический текст процесса и существующий source API. Визуальный редактор под графом использует тот же контракт: у старого этапа «Перевести на новые связи», условия всех выходов и явное подтверждение замены gates. Адресные approvals, обычные actions/fields и selection сохраняются; legacy общие approvals заменяются явно выбранными адресными. Один выход становится безусловным, прежнее условие единственного Conditions-выхода удаляется только с подтверждением. Промпты «до/после»: [контракт фаз и формы](stage-prompt-phases.md).

Сохранение всего source атомарно: `PUT /api/processes/{id}/source` с `expectedRevision`, `sourceText`, `summary`. Предварительная read-only проверка: `POST /api/processes/{id}/source/validate` с `expectedRevision`, `sourceText`. Ошибочный draft не создаёт новую версию, устаревшая revision возвращает конфликт. Никакие рабочие процессы не следует переводить ради проверки реализации.

## Единственный выход

```json
{
  "routing": "OutgoingCount",
  "transitions": [
    { "id": "next", "targetStageId": "11111111-1111-1111-1111-111111111111", "requiresApproval": false }
  ],
  "fields": [],
  "actions": []
}
```

У единственной связи **нет** `condition`, `label` или `requiresCompletion`. Она показывается зелёной как безусловный переход. Даже пустая строка `condition` не является отсутствием условия и отклоняется. Поле `targetStageId: null` завершает процесс; UUID должен принадлежать тому же блоку.

## Несколько выходов

```json
{
  "routing": "OutgoingCount",
  "transitions": [
    { "id": "next", "targetStageId": "11111111-1111-1111-1111-111111111111", "condition": "Результат готов к следующему этапу", "requiresApproval": false },
    { "id": "finish", "targetStageId": null, "condition": "Дальнейшая работа не требуется по согласованным требованиям", "requiresApproval": false }
  ],
  "fields": [],
  "actions": []
}
```

У **каждого** выхода — непустое текстовое условие до 8000 символов. Названий, категорий успех/доработка и поля «Когда переходить» в новом формате нет. При добавлении второго выхода нужно заполнить условие и первого; для удаления всех выходов кроме одного нужно явно убрать условие оставшегося. Host не выдумывает и не удаляет условия из сохранённого определения.

Условия — естественный язык для оценки агентом/человеком, не shell и не DSL. Host проверяет структуру, выбранный ID и необходимые gates, но не доказывает истинность произвольного текстового условия. На графе ветви отображаются нейтральным цветом с текстом условия.

## Работа, выбор, одобрение

- Автоматический агент возвращает `decision: { "reason": "Факты выбора", "transitionId": "next" }`; `passed` отсутствует, `repeatReason: null`. Это касается и единственной безусловной связи: ID должен быть точным.
- Отсутствие условия **не** означает пропуск основной работы, разрешений на операции, адресного одобрения или обязательного rule-review.
- Если нужен реальный ответ/действие пользователя, агент возвращает конкретный `userPrompt` и `transitionId: null`, не выбирая связь преждевременно.
- Общий completion criterion сохранённого этапа остаётся контекстом работы; он не превращается в скрытую success/rework-полярность.
- `requiresApproval: true` требует configured approval action с точным `approvalTransitionId`, принятую в текущем execution для текущих версий документов. Обычный ответ/permission или одобрение другой связи не подходят. Нельзя использовать одобрение старой редакции для перехода одновременно с выпуском новой.
- Mandatory rule-review требует явного набора защищённых этапов; source-инструменты не вправе назначать эту policy.
- `selection: "Manual"` сохраняет явный выбор человека через HTTP API внешнего AInbox, в том числе при единственном выходе. Agent заканчивает работу с `transitionId: null`, затем выбор применяется без нового рабочего LLM-вызова. Отсутствие названия связи не означает пустую кнопку AInbox: используется техническая подпись «Вариант N» и полное условие в описании.
- Лимиты остаются прежними: до 64 автоматических выходов, до 32 ручных, до 16000 байт UTF-8 условия в ручном режиме (лимит AInbox). Поля/кнопки и guards свежести/повторной доставки не меняются.

## Совместимость и инструкции агентам

`routing: "Conditions"` продолжает требовать label и condition даже для единственного выхода. Формат без routing сохраняет прежние `passed`, `requiresCompletion` и общее approval. Они не переинтерпретируются как новый формат. Старые JSON/hash-снимки читаются без пересчёта их значения.

Канонический контракт: `src/TodoGraph.Api/OpenCode/ProcessRouteInstructions.cs`. Его получают author, feedback coordinator/editor и обычный Stage worker до работы; тот же контракт входит в continuation, result-only и recovery result instructions. Целевой smoke фиксирует фактические worker input/work/result payloads для старта, продолжения и result-only; полноценный repair-authorization recovery pipeline отдельно этим smoke не воспроизводится.

Отдельный ToolWork completion runtime по-прежнему ограничен известным BSR-000357 (обязательный `passed`); поддержка новых маршрутов в нём не заявляется. Новых прав или обхода host gates контракт не выдаёт.

## Проверки и повторный запуск

Из `D:\Projects\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId stage-routes-27c6a9 -Command 'dotnet run --project tests/OutgoingCountRoutesSmoke -- --browser'
```

Сценарий использует отдельные SQLite БД в `artifacts/outgoing-count-routes/<id>`, настоящий source HTTP/API, Stage worker со scripted native responses, настоящий HTTP AInbox adapter с изолированным owner fixture. Рабочие процессы не сохраняет, реальные LLM/Telegram не вызывает. Скрипт Chrome: `D:\Projects\boy-scout\tests\OutgoingCountRoutesSmoke\browser.cjs`; видимый Chrome, `--start-maximized`, `viewport: null`, узкое **физическое** окно для адаптивной проверки. Условия и значения полей должны оставаться 16px; фотографии — в каталоге evidence.

Для проверки опубликованных UI assets на том же изолированном backend добавьте после `--browser` адрес `http://127.0.0.1:5207`. Все browser API requests проксируются только к fixture; рабочие API mutations не выполняются.

Read-only проверка установленного API:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId stage-routes-27c6a9 -Command 'dotnet run --project tests/OutgoingCountRoutesSmoke -- --live-readonly http://127.0.0.1:5207'
```

Она только читает рабочее определение, проверяет изменённый в памяти source через `/source/validate` и сравнивает неизменность source. Это не сохраняет перевод и не запускает рабочую задачу.
