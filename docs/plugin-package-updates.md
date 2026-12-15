# Обновление установленного внешнего пакета

Host/updater предоставляет явную maintenance-команду для замены **того же** внешнего
ID. Это не самообновление плагина, не разрешение на установку нового executable кода
и не новая UI-возможность мастерской. На каждом обновлении нужны отдельно выбранные
пакет и область подключения; принадлежность и disabled не меняются.

## Команда

Для подготовленного, явно установленного и работающего `isolated-v1` есть отдельный
[локальный scoped updater](plugin-local-maintenance.md) с host-owned FIFO/Shared
admission, durable receipt и journal. Совместимые backend updates этим путём обязательны:
полный updater отказывает до stop. Исключение — отдельно согласованный адресный
[offline restart repair по recovered UUID](plugin-local-maintenance.md#адресный-offline-restart-repair)
после abandoned pre-publication scoped failure; без него запрет не снимается.
Ниже остаётся restart-путь для явных изменений
host/root/dependency/UI-контракта и UI-only пакетов. Backend startup/root-DI больше
не исполняется; нужен подготовленный explicit isolated-v1, не авто-конвертация.
Статус cutover — ITR-027/031, не один marker.

Из корня репозитория, вне invoke-verify/invoke-update:

```powershell
npm.cmd run update:todo-graph -- -SessionId '<id-сессии>' -UpdatePlugin -PluginPackagePath 'D:\packages\new-version' -PreviousPluginPackagePath 'D:\packages\original-installed-version' -ExpectedPluginVersion '0.1.0'
```

Без `-UpdatePlugin` прежняя установка по-прежнему принимает только новый ID.
Обновление требует строго более новой версии, тот же ID и точную исходную версию.
Bundled IDs используют тот же explicit updater после регистрации exact original
baseline; host publish их не пересобирает. `PluginProjectId` нельзя
совмещать с обновлением: смена принадлежности не является его побочным эффектом.

`PreviousPluginPackagePath` — **оригинальный исходный пакет** установленной версии,
без host metadata и disabled, не копия всего установленного каталога с runtime-данными.
Для пакетов без managed-file inventory это позволяет определить старые файлы кода
без догадок по расширениям. Все их байты сверяются с установленными. Сохраняйте
оригинальный пакет при установке/обновлении; не пересобирайте старую версию вместо
утраченного оригинала, если байты отличаются. Его отсутствие — причина подготовить
отдельное проверяемое восстановление baseline, а не разрешение классифицировать
все файлы как executable или удалить их.

Подготовка загружает встроенный Utility manifest из `$PSHOME` текущего PowerShell
и проверяет qualified `Get-FileHash` до создания snapshots. Это важно для запуска
через npm из PowerShell7: inherited PSModulePath может выбрать одноимённый модуль
PS7 внутри Windows PowerShell5.1. SHA256/managed-file сравнения остаются обязательны;
отказ загрузки prerequisite не обходится. Регрессия npm-entry и metadata-диагностика —
`tests/PluginPackageUpdateSmoke/README.md`, ITR-008 unified-service-management-launch.

## Границы и сохранение данных

1. Под прежними FIFO locks **update → verify** до остановки делаются неизменяемые
   копии обоих source-пакетов и проверяются manifest, пути, лимиты, reparse и SHA.
2. Старый managed состав определяется исходным previous-пакетом. Новые файлы не могут
   затирать installed-файлы вне этого состава. Данные, пустые каталоги, точные байты
   `.todograph-installation.json` и `disabled` сохраняются. Старые managed-файлы,
   отсутствующие в новом пакете, не переносятся.
3. Перед заменой после штатной остановки повторяются fingerprints installed/staged.
   Изменившееся состояние требует новой подготовки; слепого повтора замены нет.
4. Старый целый каталог переносится в `previous-installed`, затем подготовленный
   каталог — на его адрес. Это **два rename, не атомарная пара**. До первого пишется
   durable `update-state.json`. Копии не удаляются; backup вне загружаемого каталога.
5. Ошибка второго move до запуска нового кода восстанавливает исходный адрес, если
   fingerprints подтверждены. Недоступность/изменение backup или занятый адрес
   не обходятся удалением: stderr указывает журнал и адресное восстановление.
6. После старта подтверждаются API/UI и конкретный ID/version/owner. Отключённый
   пакет обязан остаться Disabled и не иметь loaded endpoints, а не включиться
   ради успешной проверки. Проектные settings в БД не переписываются.

Неуправляемые данные за пределами каталога (БД, внешние сервисы, per-user storage)
не копируются и не мигрируются updater. Совместимость схемы/данных новой DLL — часть
отдельной проверки самого пакета. SHA дерева плагина **не доказывает** безопасность
возврата к старому коду после выполнения новой DLL.

## Отказ и восстановление

- Невалидные параметры/source/baseline, чужая ownership, collision, reparse и stale
  fingerprint отклоняются без замены. При отказе до остановки приложение не трогается.
- Если код ещё не запускался, helper может вернуть целую исходную копию по журналу.
- Намерение запуска сохраняется **до** старта host (`ExecutionPossible=true`). После
  этого автоматического rollback нет даже при неизменном package tree: DLL могла
  записать внешнюю БД. Updater сохраняет обе копии и объясняет, какое решение нужно.

После проверки данных/схемы, при явном решении вернуть исходную версию:

```powershell
npm.cmd run update:todo-graph -- -SessionId '<id-сессии>' -RecoverPluginUpdate 'D:\Projects\boy-scout\artifacts\plugin-installation\<transaction>\update-state.json' -ConfirmPluginDataCompatible
```

До возможного запуска нового кода `ConfirmPluginDataCompatible` не требуется.
После него этот флаг — **утверждение человека о проверенной совместимости внешних
данных**, не способ изменить возможности updater. Агент не выставляет его автоматически
и не считает согласие на разработку/обновление согласием на откат схемы.

Recovery проверяет принадлежность журнала этой установке и fingerprints. Если новое
дерево уже изменилось, восстановление отказывается даже с флагом: нельзя потерять
новые файлы/данные. Требуется отдельный data-compatible план и сохранение исходных
копий. Отказ или отсрочка не запускают повторные обновления сами.

Это maintenance CLI, не durable UI-workflow/AInbox-запрос. Пользовательский экран
установки и доставка таких решений в AInbox этим срезом не добавляются; мастерская
не получает права вызывать updater через shell. Для её будущего UI-сценария требуется
отдельный host workflow с сохранением намерения и адресным решением через AInbox.

## Проверка

Отдельная [инфраструктура scoped-maintenance](plugin-scoped-deployment.md) уже
разделяет очереди по plugin ID и Shared/Exclusive admission. Она пока не заменяет
описанный здесь установщик и не разрешает горячую замену произвольного пакета;
этот package-update путь остаётся полным штатным обновлением/restart.

Изолированные файловые сценарии и реальный PluginCatalog/DLL/HTTP/restart:
`tests/PluginPackageUpdateSmoke/README.md`. Тестовые executable-пакеты не устанавливаются
в пользовательское приложение. Фактические результаты и границы проверки —
`.agent-work/tasks/session-manager-plugin/ITR-004-update-existing-external-package.md`.
