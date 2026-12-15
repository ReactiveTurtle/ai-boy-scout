# Закреплённые входы попыток проверки этапа

Поверх [заданий по правилам](todograph-stage-rule-jobs.md) host сохраняет общий пакет материалов и отдельный `AttemptId` для каждого `CheckId` полного batch. Все попытки одного **round** ссылаются на одинаковую редакцию входов. Создание пакета только подготавливает попытки. [Явный dispatch](todograph-stage-rule-dispatch.md) отдельно запускает readonly checker; принятие результатов и gate ещё не подключены.

## Явная операция host

Префикс прежний:

```text
/api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-checks
```

1. Batch заданий уже должен существовать. `GET /input-state` возвращает `stateHash`, `workingDirectory`, `canCreate` и DB-материалы. Это readonly preview текущих сохранённых данных, не новый snapshot и не разрешение выполнять этап.
2. `POST /attempts` получает полный request:

   ```json
   {
     "requestId": "<новый UUID>",
     "expectedPlanHash": "<hash exact плана>",
     "expectedStateHash": "<hash input-state>",
     "model": "<явно выбранная модель checker>",
     "variant": null,
     "files": [{ "path": "src/example.cs", "sha256": "<ожидаемый hash текста UTF-8>" }]
   }
   ```

   Все поля обязательны, включая явный `variant: null` и `files: []`. Неизвестные поля запрещены и во вложенном file selector. Нельзя передать CheckId/AttemptId, subset правил, иной каталог или собственную версию prompt/contract.
3. Ответ содержит round `id`, `requestId`, `batchId`, `createdAt`, `inputsSha256`, закреплённый `plan`, общий `inputs` и `attempts: [{ attemptId, checkId, requirementKey }]` в порядке исходного плана.
4. `GET /attempts/{roundId}` читает сохранённый пакет и все identity. Ownership project/task/run/execution/round проверяется. Все ответы `no-store`.

Пути `files` — явный выбор **отдельных** 0–50 текстовых файлов, не roots/globs и не разрешение обходить каталог. Пустой список означает отсутствие файлов. Порядок списка канонизируется ordinal-сортировкой; дубли, в том числе различающиеся только регистром, запрещены.

Host выбирает каталог из `run.WorkingDirectory`, затем `task.WorktreePath`, затем `project.FullPath` и закрепляет его во входах. Клиент не задаёт альтернативный корень. Git не требуется: этапы анализа/согласования могут не иметь репозитория или ParentBranch. Before/after/index/diff этим сборщиком не формируются; для проверки изменений кода соответствующий Git-пакет остаётся отдельным следующим расширением, а не скрытой эвристикой.

## Что включено

`stage-rule-check-input-v1` фиксирует:

- project/task/run/execution IDs и рабочий каталог;
- название/номер/текущее и первоначальное описание задачи, branch/worktree/MR metadata, архивность и **содержимое** прикреплённых изображений;
- состояние run, текущие prompt/response/error/interaction/artifact/discussion, last user action и resume-log marker;
- выбранный execution, его номер, StageId и ссылку на native chat; выбранный stage snapshot с инструкциями, completion criteria, workflow и own rules;
- весь сохранённый журнал этого run, его артефакты с содержимым, статусами и происхождением, комментарии к артефактам. Унаследованные артефакты текущего run также входят;
- явные model/variant checker, host-owned contract version, PlanHash/StateHash и выбранные file editions с содержимым/SHA.

План с pinned project requirements и цитатами восстанавливается через прежние immutable snapshots; в attempt rows нет нового изменяемого registry правил. Модель checker задаётся отдельно от модели исполнителя этапа; доступность реального провайдера этим storage-срезом не проверяется.

StateHash вычисляется по детерминированному JSON материалов, без asOf/времени запроса и постоянно меняющихся timing counters. Поэтому смена содержимого артефакта/комментария/задачи, resume marker или выбранного snapshot меняет hash, а простой ход таймера — нет.

Это **не все возможные доказательства**. Полный native transcript, несохранённые native turns, внешние GitLab/HTTP/DB данные, состояние приложения и файлы вне выбранного списка автоматически не читаются. История заменённых run целиком не копируется. Ссылка на сессию или текст «проверено» не являются наблюдением поведения. Последующий checker должен явно сообщать недостаток доказательств; подготовленный пакет не считается успешной проверкой Source/Behavior/Execution/unspecified правила.

## Атомарность, повтор и свежесть

Новый round допустим только для текущего execution текущего активного run неархивной задачи в Running/WaitingForUser/WaitingForFeedback/Blocked. PlanHash и StateHash проверяются в общей SQLite-транзакции. Host сам создаёт полный набор отдельных AttemptId, без объединения одинаковых правил.

Избранные файлы читаются с существующими защитами `RuleReviewInputs`: относительные пути без traversal/служебных сегментов, запрет reparse points, файлов с признаками хранилищ секретов, бинарного содержимого, неправильного UTF-8 и файлов больше 1 МБ. Дополнительно запрещены неоднозначные сегменты с завершающими точками/пробелами и управляющими символами, проверяется root и его предки на reparse. Пакет ограничен 16 млн JSON-символов; превышение отклоняется без обрезания. Эти эвристики не являются сканером всех возможных секретов или OS-песочницей.

Содержимое каждого файла должно совпадать с ожидаемым SHA. После SQL-записи host повторно читает фактический header/attempt rows, проверяет полноту/checksum и перечитывает файлы перед commit. Ошибка или замеченная гонка откатывают весь round. SQLite сериализует конкурирующие host, включая изменения DB lifecycle во время capture.

Файловая система и SQLite не образуют одну атомарную транзакцию: повторное чтение обнаруживает наблюдаемые изменения, но не гарантирует общий момент времени для всего worktree или отсутствие изменения сразу после последнего чтения. Закреплены конкретные прочитанные редакции. Отдельный dispatch повторяет проверки свежести перед работой и сохранением raw answer; принятый результат и gate пока не подключены.

Повтор **того же RequestId с теми же параметрами** возвращает прежние round/attempt IDs и входы, не перечитывает живые файлы и ничего не активирует. Это работает после удаления файлов, stop/advance/switch и перезапуска host. Изменение параметров или другой batch под тем же RequestId даёт 409. Для нового полного набора попыток нужен новый RequestId и свежий выбор входов; старые пакеты не переписываются.

Read/replay истории не объявляют пакет актуальным. Пустой план сохраняет round с нулём attempts, а не фиктивный успех. Состояния LegacyUnknown/NotPublished/Published остаются в плане без переименования в verified.

## Хранение и повреждения

Additive migration `20261117162411_PinStageRuleAttemptInputs` добавляет:

- `stage_rule_attempt_rounds`: host ID, BatchId, глобально уникальный RequestId, время, канонический request JSON, полный immutable input JSON, InputsSha256 и RoundSha256;
- `stage_rule_check_attempts`: host AttemptId, RoundId и CheckId; unique `(RoundId, CheckId)` и FK к настоящим round/job.

InputsSha256 защищает редакцию общего пакета; RoundSha256 связывает header, request, input hash и полный канонический перечень CheckId/AttemptId. Read требует exact coverage исходного batch и проверяет связи/профиль/внутренние file/state hashes. Потерянный/лишний/чужой attempt, подменённые ID, содержимое или checksum дают conflict без регенерации. Это контроль целостности, не криптографическая подпись против оператора БД, способного согласованно переписать либо удалить записи.

## Проверка

`tests/StageRuleAttemptsSmoke` использует настоящие HTTP endpoints, SQLite, файлы и production services без живой модели. Общий runner запускается из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId rule-review-design-7e81a4cf -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-attempts.ps1'
```

Runner также выполняет выбранные jobs/plan/capture/recovery/resume/native/storage/collector/review регрессии. Нового UI нет; прежние browser-сценарии используют видимый Google Chrome. Пользовательская БД и установленное приложение не обновляются.

Подтверждённый прогон 2026-11-17: полный runner `44bdb831c52f48fca6e49acb75634535` — PASS. Evidence `artifacts/stage-rule-attempts/f37fac7fc65549368f8571a21569d572`; `before-restart.json` и `after-restart.json` точно совпадают. Проверены два независимых host, сохранение task/artifact/comment/image/file editions, file/DB stale, исключение timing counters, файловая гонка перед commit, SQL error/исчезнувший child/подменённый header rollback, read corruption без ремонта, ограничения файлов с настоящими junction, ownership, пустые планы, lifecycle/history/restart и отсутствие нового native dispatch. Это не подтверждение работы ещё не подключённых worker/results/gate или качества реальной модели.
