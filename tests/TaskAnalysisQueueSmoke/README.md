# Независимая очередь анализов задачи — ITR-001

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-analysis-8f3a61 -Command 'dotnet run --project tests/TaskAnalysisQueueSmoke/TaskAnalysisQueueSmoke.csproj'
```

Сценарий создаёт только изолированную SQLite/HTTP fixture в `artifacts/task-analysis-queue/<guid>`. Проверяет additive upgrade, snapshot drift, ручной запрос, конкурентную дедупликацию, безопасный GET, неверный project/request/cursor, восстановление сервисов и постоянную границу включения автоматики. Автозапрос создаётся после Completed всей задачи, не после этапа/stop. Ручной промежуточный анализ не заменяет итоговый; старые завершённые задачи доступны вручную, не создавая backlog.

Этот smoke проверяет **только очередь**, не модель/отчёт или UI. Терминальные квитанции потребителя и завершение задач в fixture задаются явно; работа анализатора проверяется отдельно в `tests/TaskAnalystSmoke`. Дополнительно проверяется откат analyst-схемы к queue-схеме и повторное обновление с сохранением исходных request identities/status. Реальные задачи, процессы, native OpenCode и установленное приложение не меняются.
