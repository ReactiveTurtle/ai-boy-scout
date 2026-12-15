# Очередь: чтение и атомарная публикация снимка

Из корня, только под общей блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'dotnet run --project tests/WorktreeQueuePersistenceSmoke'
```

Собственная папка `artifacts/worktree-queue-persistence/<uuid>/`, итоговый `result.json`.
Настоящая plugin DLL и FileStream/flush/rename, без Git и удаления рабочих папок.
Никакого доступа к пользовательской очереди и автоматически повторяемых mutations.

- 6 параллельных читателей, 500 записей; делегат каждой записи вызывается ровно1раз.
- Отдельный процесс удерживает snapshot mutex/reader: обычные Read и publish ждут
  освобождения; фоновая запись завершается после освобождения.
- Настоящее завершение процесса без ReleaseMutex: OS-abandonment освобождает
  владение, но повреждённый JSON всё равно отвергается.
- Два store instances/писателя: writer lease не теряет изменения.
- Внешний raw-reader, который не участвует в snapshot protocol, на Windows остаётся
  явной блокировкой: отказ публикации не приводит к изменению исходных данных/retry.
- Corrupt/oversized JSON и readonly (Windows) не обходятся; исходные байты сохраняются,
  временные файлы после отказа убраны. Атрибуты меняются только у собственной fixture
  ради проверки guard и восстанавливаются тестом, не кодом продукта.

Baseline до fix: `2bcbdadc89934bfd910b6e55975a9162/result.json`, held shared-delete
reader и конкурентные Read воспроизводят UnauthorizedAccess0x80070005.
Полная проверка результата удаления/retention/recovery остаётся в
`tests/WorktreeRemovalQueueSmoke/README.md`: этот persistence-only тест её не заменяет.
