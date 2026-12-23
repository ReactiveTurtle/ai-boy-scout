# Адресная коррекция №24/16 и checkpoint legacy-истории

Решения человека: «Да, выполнить коррекцию» только ошибочных рёбер24→25,16→25,
в порядке24до16 и после реального прогресса24; затем «Доработать и продолжить»
после штатного отказа Q1 для неполной истории16. Дополнительного общего разрешения
на retry, permissions, restart или другие задачи эти решения не дают.

## Owner scripts

Source commit/FF `122cc0a3f390cb34f89db9e4c90b68d5e2e9bc26`,6относящихся файлов.
Существующий dispatcher читает canonical CLI в каждом проходе/child: host/плагины/
OpenCode/dispatcher/workers этим изменением не обновлялись и не перезапускались.
Новый immutable checkpoint явно сохраняет `prefixComplete=false`; начальные события
не выдумываются. Обе history validation paths проверяют привязку префикса и suffix.

| Original verification | Outcome |
| --- | --- |
|`b62309798d324c3c8ea59e3182518d4c`|Completed/0,107адресных assertions|
|`bcd7f7ac950a4f388695842f193c4548`|Completed/0,15suites, входы неизменны|

LegacyQ2:96assertions/24denials, normalQ2:74/24, Q1:127/41, Q3:23/9scenarios;
deferred400/74, transition196denials; resolution/reconciliation/status/queue/dependency/
slots/issued/blocked/lifecycle PASS. Только собственные temporary Git/queue/inert
transport fixtures, не production native calls. Static self-review, не независимое ревью.

## Реальная проверка

№24 continuation принят20:12:59Z; canonical owner lock-state handoff20:13:47Z.
Correction `90229229-5d82-4947-9180-3694abac1fae`, original request
`b5be389b-984a-4aa8-a7cf-5252de7f0213`.

№16 первая регистрация отказала **до записи intent/доставки**:3события начинались
с waiting→active, без начального префикса. По новому решению checkpoint
`c34f3782ad55481d8a9f9153d9f28725` применён22:01:29Z, исходные3события/Block/
operations/resolutions сохранены. Затем Q1 использовал прежний CorrectionId
`85f23993-be63-4013-9898-c008c1ea27e4` и новый свежий count4, не новый GUID.
Existing dispatcher prepare/delivery завершились0. Original request
`d7f78a88-ab4d-4989-8250-4f190bacf952` принят22:04:41Z;
canonical owner lock-state handoff **22:08:47Z** подтвердил реальное продолжение.

Обе квитанции ExactOriginalAccepted/PromptAck, по одной publication/handoff audit
записи. Последовательность соблюдена; это не только Sent/nativeIdle/текст агента.
Original Unknown receipts24/16 побайтно совпали с хешами свежих inspect до коррекции;
старые LockOperations остались Executing/exitCode=null, resolutions и ResumeDelivery
не изменились. Старые команды не повторялись и не объявлялись PASS/Quiescent.

На22:09Z обе correction HandedOff/currentBlock=null:24waiting/pool-1,
16active/pool-3. Это результат продолжения, **не завершение UI/обновляющих задач**.
Новые реальные вопросы/permissions остаются у исходных владельцев; здесь не отвечались.
Уточнение сортировки «старые ответы выше внутри категорий» сохранено один раз как
№40, assigned pool-2/blocked до интеграции24, без второй UI-реализации в этой сессии.

Полные original arguments/receipts/final canonical snapshots:
`C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/queue-audit-20261221-a81c7e/queue-correction-release/`.
Исходники сохранены локально; push не выполнялся. UI/независимая реализация плагина,
AInbox/№29runtime/№36production и nativeCAS не проверялись этим срезом.
