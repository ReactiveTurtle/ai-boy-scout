# Host-only release: fixed OpenCode2.2.7 compatibility

После адресного решения «Ревью и установка» whole14 static review — PASS без
замечаний (без независимого rerun). Source commit/FF:
`1f4cfe6d2eea8c79380963cd1364bf8346d76e9b`; blobs совпали с frozen snapshots.
Private chain `3b6597ee42864321a472a85083b7ef60` Completed/0, все7этапов PASS:
227matrix60, publicG1294,227G1294,WorkTurn254,Pending216,inspection100,actual guidance.

Установлен host `1.0.0+1f4cfe6d2eea8c79380963cd1364bf8346d76e9b` штатным updater.
Development-chat **1.3.7 не пересобирался и не заменялся**. Состав/версии/ownership
публичного каталога плагинов не изменились; target project enabled/available, healthok,
пять host/SDK/SessionManagement/UI-файлов совпали со staging.

| Original operation | ID | Outcome |
| --- | --- | --- |
| Host deployment |`b487ba4682f8471e8631a9dafcda7876`|Completed/0|
| Nested build/publication |`83a8198f7ddb45b5911dcabfadcee9c3`|Completed/0|
| Root admission SM2.0.2+DC1.3.7 |`52b31a00-b9bd-4c66-a950-d7a1ab126f85`|RestartPrepared до Stop|
| Installed checks |`545b8ea84d2b49279434c637403b134f`|Completed/0,9serialGET200|

Staging: `artifacts/todograph-host-prepared/c1056868b50e433fb5949bedf065f9d7`.
Исходная заявка штатно дождалась общей build FIFO; второй wrapper не запускался.
OpenCode/dispatcher/worker-сессии не перезапускались; Recover/Unknown retry не было.

**19:47UTC:** обе исходные ссылки №24/16 подтвердили WorkTurn Complete=true,
nativeState Idle, questions/permissions/queuedInput=false, terminal Observed/succeeded/
finish=stop со стабильными latest idle и preceding assistant IDs. Inspector по-прежнему
показывает8различий с public snapshot — это ожидаемая диагностика, не отказ227профиля.
Эти наблюдения **не admission/consent/native CAS** и не разрешение повтора старых команд.

**19:48UTC:** canonical queue read подтвердил24/16 blocked/pending25, correction=null;
historyCount24=6,16=3. Очередь этим выпуском не менялась. Исправление ошибочных рёбер
и реальное продолжение24затем16 — отдельное адресное решение с fresh owner guards.

Все source/release commits сохранены локально, push не выполнялся. SDK/plugin API,
owner continuation journal и queue contracts не изменялись. Полные receipts/DTO/GETs:
`C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/opencode-227-compatibility-release/`.
