# Проверка wishes

Все команды запускаются из корня worktree через общий wrapper с ID своей сессии.
Собранный пакет и installed каталог не взаимозаменяемы.

## Private host

```powershell
powershell.exe -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '$env:WISHES_BROWSER="1"; dotnet run --project tests/WishesPluginSmoke -c Release -- "<готовый-пакет/wishes>"'
```

Проверяет actual isolated plugin/private HTTP, публичный CLI очереди в собственном
Git fixture, caller-bound SessionManagement bridge с контролируемым root service,
общий budget4/16, ошибки и независимость загрузки. Нативные сессии не создаются;
toggle ownership/disabled выполняется только в own fixture. Browser — видимый Google
Chrome, `--start-maximized`, `viewport:null`. Evidence: `artifacts/wishes-plugin/<id>`.

## Установленное приложение

```powershell
powershell.exe -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/WishesPluginSmoke/installed.mjs artifacts/wishes-installed-my-run 1.0.1'
```

Output должен быть новым. При необходимости задайте `PLAYWRIGHT_MODULE` путём к
локальному `playwright/index.mjs`; иначе используется существующий npm-cache этого
компьютера. Пакеты не устанавливаются скриптом. TodoGraph должен работать на5207;
проверяется проект TodoGraph `58fdc758-a4ff-41f7-b9c0-dae4ed019fc1` и точная версия.

Сценарий открывает настоящий проект, находит видимую вкладку «Пожелания» и переходит
на неё обычной навигацией host. Проверяет очередь/dispatcher PID до и после, реальные
SessionManagement outcomes, задержанную строку без блокировки остальных, фильтр,
локальный повтор чтения, keyboard Enter, размер текста16/14/16px, подпись фильтра
в одну строку и отсутствие горизонтального overflow. Нет искусственного viewport,
resize или узкого прогона. Ошибка queue read эмулируется только interception этого
браузера; сервер, очередь и настройки не изменяются.

Вызовы с побочными эффектами блокируются; Start/Stop/build/создание задач/сессий и
ответы на decisions запрещены сценарием. Удалённые/незарегистрированные worktree
могут давать честную ошибку preview; это не подтверждение Idle и не повод восстанавливать
их ради PASS. Проверяется отказ owner API и UI для чужого проекта ServiceManagement.
Старые повреждённые названия отображаются без переименования владельцем-плагином.

`result.json` содержит фактические ответы/проверки. Ключевые PNG: `wishes-final.png`,
`wishes-history.png`, `wishes-read-error-retains-data.png`, `wishes-filter.png`.
При ошибке сохраняются `failure.png`/`failure.json`. Просмотрите PNG до отчёта:
наличие файла/assertions не заменяет визуальное саморевью.

Не проверяются перезагрузка/login Windows и настоящий crash production dispatcher;
recovery проверяется отдельным owned `tests/wish-pool-task-smoke.ps1`.
