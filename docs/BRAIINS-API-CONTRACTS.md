# Проверенные контракты Braiins Public API для настроек

## Target

`GET /api/v1/configuration/miner` возвращает `tuner.tuner_mode` (enum 1 = power target, 2 = hashrate target), `tuner.power_target.watt` и `tuner.hashrate_target.terahash_per_second`. Диапазоны для конкретного майнера читаются из `GET /api/v1/configuration/constraints` (`tuner_constraints.power_target` либо `tuner_constraints.hashrate_target`, поля `min`/`max`). Для записи документированы `PUT /api/v1/performance/power-target` с телом `{"watt":3730}` и `PUT /api/v1/performance/hashrate-target` с телом `{"terahash_per_second":190}`. `GET /api/v1/performance/mode` — конфигурационное представление режима и цели, отличное от runtime `GET /api/v1/performance/tuner-state`; последняя содержит `current_target`, который может меняться под влиянием DPS. Если `configuration/miner` не содержит активное поле, приложение делает fallback к `performance/mode`, но не к `tuner-state`.

## DPS

Запись выполняется `PUT /api/v1/performance/dps`. REST request schema включает `enable`, `enable_shutdown`, `shutdown_duration.hours`, `mode` (1 = Normal, 2 = Boost), `on_start_target_percent` и `target.target.powertarget` либо `target.target.hashratetarget`. Power-ветка содержит `power_step.watt` и `min_power_target.watt`; hashrate-ветка — `hashrate_step.terahash_per_second` и `min_hashrate_target.terahash_per_second`. Read-back берётся из `GET /api/v1/configuration/miner.dps`; допустимые интервалы — из `GET /api/v1/configuration/constraints.dps_constraints`. DPS следует показывать/применять только при обычном tuner. По документации Braiins Continuous Tuner 26.11 отключает DPS power steps; DPS не следует автоматически совмещать с Continuous.

## Cooling и поведение вентиляторов при паузе

REST OpenAPI подтверждает `PUT /api/v1/cooling/mode`. Тело запроса — oneof wrapper из одного ключа (`auto`, `manual`, `immersion` или `hydro`). Температура передаётся как `{"degree_c": <number>}`; API описывает диапазон 0–200 °C и предоставляет device-specific min/max/default в `cooling_constraints`.

В `auto` поддерживаются `target_temperature`, `hot_temperature`, `dangerous_temperature`, `minimum_required_fans`, `min_fan_speed`, `max_fan_speed` и `pause_mode`. В `manual` доступны те же три температуры, `minimum_required_fans`, `fan_speed_ratio` от 0.0 до 1.0 и `pause_mode`. Для `minimum_required_fans` применяются индивидуальные границы `cooling_constraints.minimum_required_fans`. Вложенная форма паузы: `pause_mode.mode.auto = {}` либо `pause_mode.mode.manual = {"pause_cooldown_fan_speed_ratio":0.5}`. UI не предоставляет настройку длительности и не отправляет `fan_pause_runtime`. Приложение строит частичный payload только из полей с включёнными флажками и read-back сверяет только те значения, которые были отмечены и отправлены; режим проверяется отдельно.

`GET /api/v1/cooling/state` возвращает датчики и фактическое состояние вентиляторов, а не сохранённые температурные пороги. Смена cooling mode может сбросить поля, не относящиеся к новому режиму, на значения по умолчанию. Поэтому write-payload содержит только отмеченные и применимые к выбранному mode поля. Фактические доступные значения и диапазоны определяются constraints конкретного майнера.

## Pause, Resume, Restart BOSminer и Reboot устройства

- Приостановка майнинга: `PUT /api/v1/actions/pause`, успешный ответ — JSON boolean. Клиент считает действие принятым только при HTTP success и значении `true`; `false` или ответ другого типа отмечается как неуспешный результат.
- Возобновление майнинга: `PUT /api/v1/actions/resume`, те же правила для HTTP-статуса и boolean.
- Перезапуск процесса майнинга: `PUT /api/v1/actions/restart`, успешный ответ — JSON boolean о том, работал ли mining до команды. Приложение принимает любой корректный boolean вместе с успешным HTTP-статусом. **Restart BOSminer** начинает PUT после авторизации и немедленно возвращает статус «команда отправлена; ответ API ожидается»; boolean/ошибка наблюдаются отдельно в фоне и позже обновляют соответствующую строку ASIC через WPF Dispatcher. Четыре одновременных авторизации/запуска PUT ограничивают скорость старта массовых команд; ожидание REST-ответов не блокирует отправку следующих устройств. Тайм-аут/сетевая ошибка показываются как неопределённый результат («команда могла быть выполнена»), без автоматического повтора. API boolean сообщает о состоянии mining до команды, но не подтверждает завершение перезапуска и повторный запуск хеширования.
- Перезагрузка самого ASIC: `PUT /api/v1/actions/reboot`, успешный ответ — HTTP `204 No Content`. Успешный HTTP-статус означает принятие команды, но не подтверждает завершение загрузки устройства.
- Массовые команды доступны выбранным online устройствам и требуют предпросмотр/подтверждение. Обычная очередь ограничивает четыре одновременных операции; у Restart BOSminer отдельно ограничены четыре этапа авторизации/старта PUT, при этом поздние REST-ответы обрабатываются по ASIC в фоне. Токен заново получается через `POST /api/v1/auth/login` для каждого ASIC; секреты не сохраняются.

## Телеметрия вентиляторов и hashboard

`GET /api/v1/cooling/state` возвращает массив `fans`; у элемента документированы `position` и `rpm`, где `rpm` — фактические обороты в минуту, а `target_speed_ratio` — отдельная целевая/PWM-доля. Таблица показывает фактические RPM отдельно по вентиляторам. Отсутствующий `rpm` остаётся `—`, а явное `0` не подменяется неизвестным значением. Число работающих вентиляторов по-прежнему определяется как RPM > 0.

`GET /api/v1/miner/hw/hashboards` возвращает `hashboards[].stats.real_hashrate` и `hashboards[].highest_chip_temp`. Hashboard `real_hashrate.last_5m.gigahash_per_second` переводится в TH/s делением на 1000. Для колонки температуры используется строго `highest_chip_temp.temperature.degree_c`: приложение берёт наибольшее валидное значение среди плат, а не общий `cooling/state.highest_temperature`. Если API не вернул компонент, его значение в UI неизвестно (`—`); неполные board metrics не превращаются в нулевые показания.

Во вкладке настроек мониторинга пользователь отдельно выбирает опрос miner stats, RPM вентиляторов, hashrate hashboard и Max chip temperature. В режиме мониторинга fan и hashboard endpoints запрашиваются отдельной фоновой задачей, не внутри десятисекундного вызова `miner/stats`; невыбранные endpoint-ы пропускаются. RPM читается из `cooling/state`, а hashrate и Max chip используют общий `/api/v1/miner/hw/hashboards`, но непрошенная метрика не перезаписывается. ASIC распределяются по шести ротационным группам; очередь ограничена двумя одновременно опрашиваемыми устройствами, каждая optional GET-операция имеет тайм-аут 1 секунда. Если предыдущая задача ещё выполняется, очередной запуск пропускается. Это сохраняет приоритет stats polling и ограничивает дополнительную нагрузку; на крупном/медленном парке датчики могут обновляться реже номинальной минуты. Переключатели сохраняются локально.

Фильтр «Нулевой хеш» основан на равном нулю общем `miner_stats.real_hashrate.last_5m`; фильтр «Низкий хеш» включает только положительные значения ниже пользовательского порога в TH/s. Значение по умолчанию — 100 TH/s, сохраняется локально в `application-settings.json`, редактируется в «Настройки → Сканирование». Нулевой и неизвестный хеш исключены из фильтра низкого хеша.

## Целевые официальные источники

## Экспериментальное обновление системы Braiins OS

Официальная REST-операция — `POST /api/v1/upgrade/system-upgrade`, multipart/form-data. Сначала отправляется `metadata` (`application/json`) с `size` и `hash` — десятичный размер и SHA-256 hex точных байтов архива — затем `data` как бинарный пакет. В metadata также передаются `discard_settings` (по умолчанию `false`) и `disable_cleanup` (в реализации `false`). Архив ограничен 100 MiB. Release-root SSH-пакеты Zynq/Cvitek требуют `.checksum` и detached `.asc` от Braiins-ключа с закреплённым fingerprint `210C54F2DED0F605F54A0A8F51B09A57616D9548`. Для AM3-AML и BBB/NAND официальный feed предоставляет checksum sidecar, но не detached signature; эти пакеты обозначаются как менее доверенные, проверяются по HTTPS + SHA-256, а встроенные `MODE=nand` и `CONTROL.BOARD` строго валидируются до отправки.

Успешный контракт для текущей реализации — HTTP `204 No Content`, означающий принятие system task, но не завершение обновления/перезагрузки. HTTP `409 Conflict` означает, что системная задача уже выполняется. Автоматических повторов нет, поскольку после timeout результат отправки может быть неопределённым. В используемом контракте нет проверки завершения через task polling; после ответа 204 необходимо независимо проверить последующую доступность и версию ASIC.

UI допускает строгие mapping из `GET /api/v1/miner/details`: `ZYNQ_BM3_AM2` (7) + `ZYNQ` (4) → `zynq-bm3-am2`; `CVITEK_BM1_AM2` (6) + `CVITEK` (1) → `cvitek-bm1-am2`; `AM3_AML` (4) + `AML` (3) → `am3-aml`; `AM3_BBB` (3) + `BBB` (2) → `am3-bbb`. Нумерация enum соответствует официальному `proto/bos/v1/miner.proto`. `AM2_S17` + `AML` больше не разрешается: это не нужная пользователю модельная группа.

AM3-AML package `firmware_*_aarch64_armv8-a.tar` и BBB/NAND package `firmware_*_omap.tar` имеют `MODE=nand` и точный `BOARD` (`am3-aml`/`am3-bbb`). BBB NAND файл не перечислен в directory index: его имя получается из точной версии опубликованного `sd-firmware_*_omap.tar` без префикса `sd-`; его собственный `.checksum` обязан быть получен и совпасть по имени до отображения кандидата. Сам `sd-firmware_*` имеет `MODE=sd` и не отправляется в system-upgrade. Приложение не определяет, загружен ли выбранный BBB с NAND или SD; пользователь обязан подтвердить NAND в предупреждении. Initial install и SD boot остаются в Braiins Toolbox. ASIC model не заменяет API identity.

- Braiins Public REST OpenAPI JSON (версия может меняться; при последнем чтении `latest` поле `info.version` вернуло 1.8.0): https://developer.braiins-os.com/latest/openapi.json
- Braiins Public REST API documentation: https://developer.braiins-os.com/latest/openapi.html
- Официальная схема hashboard stats и `highest_chip_temp`: https://raw.githubusercontent.com/braiins/bos-plus-api/main/proto/bos/v1/miner.proto
- Официальная схема `FanState.rpm` и `position`: https://raw.githubusercontent.com/braiins/bos-plus-api/main/proto/bos/v1/cooling.proto
- Официальные единицы `GigaHashrate` и `Temperature.degree_c`: https://raw.githubusercontent.com/braiins/bos-plus-api/main/proto/bos/v1/units.proto
- Официальная схема Performance/DPS: https://raw.githubusercontent.com/braiins/bos-plus-api/main/proto/bos/v1/performance.proto
- Официальная схема Cooling и PauseMode: https://raw.githubusercontent.com/braiins/bos-plus-api/main/proto/bos/v1/cooling.proto
- Официальный Public API changelog: https://academy.braiins.com/braiins-os/papi-changelog
- Описание DPS: https://academy.braiins.com/braiins-os/dps
- Continuous Tuner: https://academy.braiins.com/braiins-os/continuous-tuning
- Braiins firmware feed: https://feeds.braiins-os.com/
- Braiins Toolbox firmware procedures: https://academy.braiins.com/en/braiins-toolbox/cmd-firmware

REST поля и примеры выше сверены с OpenAPI JSON и официальными protobuf-схемами; для установленного устройства его API/firmware остаются источником применимых constraints и read-back. REST API не следует смешивать с gRPC сериализацией; имена oneof-вариантов в REST payload берутся из OpenAPI JSON mapping.
