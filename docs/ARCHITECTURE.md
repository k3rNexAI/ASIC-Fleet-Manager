# Архитектура и Braiins API

## Слои приложения

- **Domain** (`AsicFleetManager.Core/Domain`) описывает snapshot майнера, tuner enum, credentials и пользовательский pool profile. У доменных типов нет зависимости от WPF.
- **Services** содержит `IMinerApiClient`, Braiins REST адаптер и парсер IP/CIDR. Здесь расположены сетевые вызовы, JSON контракт, capability checks и read-back verification.
- **ViewModels** координирует обнаружение, selection и пакетную очередь. Для массовых действий сперва строится preview, после отдельного согласия выполняются per-device операции с ограниченным параллелизмом.
- **Views** (WPF/XAML) отображают состояние в главном окне, окне настроек и ограниченном по высоте прокручиваемом окне подтверждения. Код-behind также передаёт пароль ASIC из `PasswordBox` в память ViewModel; пароли пулов вводятся открыто в обычных полях и не сохраняются.

## Проверенные публичные REST операции

- Login: `POST /api/v1/auth/login` с username/password; ответ содержит token.
- Чтение майнера: `GET /api/v1/miner/details`.
- Hashrate и потребление: `GET /api/v1/miner/stats`; `miner_stats.real_hashrate.last_5m.gigahash_per_second` конвертируется в TH/s, `last_5s` выводится отдельно, а `power_stats.approximated_consumption.watt` отображается как приблизительное потребление. Таблица повторно запрашивает эти статистики онлайн-устройств каждые 10 секунд с ограничением восьми одновременных запросов.
- При каждом новом live-ответе `DeviceRow` сравнивает оба хешрейта с предыдущим значением: повышение отображается зелёным, снижение — красным, отсутствие изменения/начального сравнения сохраняет стандартный цвет.
- Elapsed: `system_uptime_s` из miner details; поддерживается legacy `system_uptime`. Поля `bosminer_uptime_s` не используются, чтобы отображаемое время соответствовало uptime операционной системы ASIC.
- Модель ASIC берётся из актуального строкового поля `miner_identity.miner_model`; если его нет, парсер поддерживает `miner_identity.name`, `miner_identity.model` и legacy-поля верхнего уровня. Snake_case и camelCase имена полей нормализуются.
- Чтение возможностей: `GET /api/v1/configuration/constraints`; continuous tuner определяется через `tuner_constraints.tuner_types`.
- Чтение конфигурации: `GET /api/v1/configuration/miner`; текущий тип — `tuner.tuner_type`, сконфигурированный target — `tuner.power_target.watt` либо `tuner.hashrate_target.terahash_per_second` согласно `tuner.tuner_mode`, а `pool_groups` в этом же ответе используют для инвентаря пулов вместо отдельного `GET /api/v1/pools/`. Поля соответствуют `TunerConfiguration` из [официальной схемы Braiins](https://raw.githubusercontent.com/braiins/bos-plus-api/master/proto/bos/v1/performance.proto). После login чтения выполняются последовательно, чтобы не создавать REST-бурст на ASIC.
- Колонка Target показывает заданную конфигурационную цель из `configuration/miner`, соответствующую настройке **Configuration → Performance → Power/Hashrate Target**. Endpoint `performance/tuner-state` не опрашивается для этой колонки: его `current_target` описывает runtime-состояние и может отличаться при Dynamic Performance Scaling; Braiins отдельно документирует такое снижение цели в [описании Configuration → Performance](https://academy.braiins.com/braiins-os/configuration). Approximate consumption независимо читается из `miner/stats`.
- Вентиляторы: `GET /api/v1/cooling/state`; `fans[].rpm > 0` считается работающим вентилятором. API не предоставляет отдельный булев статус исправности; UI выводит отношение работающих вентиляторов к количеству entries `fans`. Если endpoint недоступен либо не отвечает за 1 секунду, отображается `—`, а не `0/0`; медленный optional read не должен сорвать весь scan timeout.
- Hashboard: `GET /api/v1/miner/hw/hashboards`; для каждого элемента `hashboards[].stats.real_hashrate` проверяется положительный хешрейт (в первую очередь окно `last_5m`). Фильтры 0/3–3/3 активны только при телеметрии ровно трёх плат и наличии метрики для каждой; недоступность/неполнота остаётся неизвестным значением, а не нулём. Optional read ограничен тайм-аутом 1 секунда.
- Задать тип: `PUT /api/v1/performance/tuner-type` с JSON `{ "tuner_type": 2 }` для CONTINUOUS или `1` для NORMAL. Успешный ответ содержит выбранный tuner_type. `save_action` в REST схеме устарел и игнорируется.
- Считать configured Target: `configuration/miner.tuner.tuner_mode` определяет единицы и активную цель (`power_target.watt` либо `hashrate_target.terahash_per_second`). Если конфигурация не содержит активное значение, применяется конфигурационная модель `GET /api/v1/performance/mode`; runtime `tuner-state.current_target`/`profile.target` никогда не является fallback. Режим enum неизвестен — показывается `—`, без догадки по наличию одного из двух значений.
- Задать Target: `PUT /api/v1/performance/power-target` с `{ "watt": ... }` либо `PUT /api/v1/performance/hashrate-target` с `{ "terahash_per_second": ... }`. До записи проверяется действительная граница `tuner_constraints.power_target`/`hashrate_target`; отсутствующие constraints не считаются разрешением.
- DPS: `PUT /api/v1/performance/dps` использует request JSON с `enable`, `enable_shutdown`, `shutdown_duration.hours`, `mode`, `on_start_target_percent`, и `target.target.powertarget`/`hashratetarget`. Конфигурационный read-back имеет другие имена (`enabled`, `shutdown_enabled`) и плоские `power_step`/`min_power_target` либо hashrate equivalents. Все заданные поля, включая mode, initial target и duration, должны присутствовать и совпасть при read-back. DPS команда принимает только выбранные устройства, для которых скан подтвердил Normal tuner; неприменимые Continuous/Unknown устройства пропускаются. Constraints шага и минимальной цели обязательны.
- Cooling: `PUT /api/v1/cooling/mode` принимает oneof `{ "auto": ... }`, `{ "manual": ... }`, `{ "immersion": ... }` или `{ "hydro": ... }`. Температуры — `Temperature.degree_c`; Auto задаёт целевые/высокую/опасную температуры и min/max fan speed; Manual — температуры, `fan_speed_ratio` и pause mode. Для Auto/Manual поддерживаются `pause_mode.mode.auto = {}` либо `pause_mode.mode.manual` с `pause_cooldown_fan_speed_ratio` и числовым `fan_pause_runtime` enum (1 limited, 2 indefinite). Проверяются фактические ограничения температуры и скорости вентилятора, включая pause cooling ratio; отсутствие применимого constraint отменяет отправку. Read-back проверяет режим и все записанные поля. Настройки, не принадлежащие выбранному режиму, не отправляются.
- Чистые REST тела Target/DPS/Cooling строятся в `BraiinsApiPayloadBuilder`; тесты сверяют сериализованный JSON со схемой, в том числе numeric enum и oneof nesting.
- Пулы: `GET /api/v1/pools/`, `POST /api/v1/pools/`, `PUT /api/v1/pools/batch`, `PUT /api/v1/pools/{uid}`. `GET /api/v1/pools/` возвращает top-level JSON array pool groups с `pools[].url` и `pools[].user`; parser поддерживает этот формат и обёрнутый `pool_groups` array. Эта версия приложения использует чтение и update existing-group route `PUT /api/v1/pools/{uid}`.
- При обновлении группы REST body должен содержать `name`, `pools` и при наличии `load_balance_strategy`, но group UID задаётся только в URL. При создании UID не передают; создание пока намеренно не реализовано.
- Список pool groups в batch PUT полностью заменяет существующие группы, поэтому для обычного назначения профиля он не используется.
- Три строки редактора формируют до трёх endpoint-ов. В каждой записи `user` индивидуален для ASIC: к введённому worker prefix без дополнительной точки добавляются третий и четвёртый октеты адреса в формате `XxY`. Таблица инвентаря создаёт отдельные `Pool N` / `Worker N` колонки для всех найденных пулов из всех pool groups; пароли API не возвращает.
- Команда копирования пулов берёт URL и worker с одного выбранного онлайн ASIC, снимает распознанный IP-суффикс worker-а и очищает поля пароля: API секреты не возвращает.
- Таблица позволяет выбирать ячейки/строки и копировать значения через `Ctrl+C` без заголовков, перетаскивать столбцы и прокручивать их по горизонтали. Все исходные и динамические столбцы имеют независимую фиксированную ширину; resize одной колонки не перераспределяет остаток доступного пространства на остальные. Высота строк изменяется вместе с font size 8–20; текст кнопок, заголовков и ячеек центрируется. Настройки видимости обычных столбцов и отдельно URL пулов/worker-ов, font size, точности TH/s, формата Elapsed и порядка столбцов сохраняются в `%LOCALAPPDATA%/ASIC Fleet Manager/device-table.json`; старое поле `showPools` мигрирует в оба новых флага, учётные данные туда не попадают.
- «Выбрать все диапазоны» — первый элемент компактного прокручиваемого списка с табличной подачей строк; он синхронно включает/отключает все диапазоны. Над списком расположены `+` / `−`; сетевые строки остаются редактируемыми, компактными и прокручиваются пиксельно.
- Над панелью настроек показаны десять компактных кнопок-фильтров в одну строку: онлайн, выбранные строки, 0/3–3/3 работающих hashboard и 1/4–4/4 работающих вентиляторов. Фильтр выбранных строк опирается на текущий набор выделения и включает офлайн-строки независимо от Only Success. Счётчики обновляются при поступлении результатов скана. Размер/отступы кнопок оставляют видимыми обводки.
- Диапазоны и scan options (ручная параллельность 1–512, timeout, Only Success, monitoring switch) хранятся отдельно в `%LOCALAPPDATA%/ASIC Fleet Manager/application-settings.json`; при выключенном мониторинге запланированные API-опросы пропускаются и `last_5s` остаётся на последнем полученном значении. Пароли и токены не сохраняются.
- Каждое поле, показанное в таблице результатов, имеет соответствующий переключатель видимости в «Настройки → Таблица устройств», включая Target, approximate power и число вентиляторов.

## Смысл Continuous Tuner в 26.11

BOS 26.11 Public API добавляет выбор tuner type. Клиент не делает предположений о поддержке модели: считывает tuner constraints; значение Continuous принимается только при наличии в списке поддерживаемых режимов и firmware 26.11+. Запрос после ответа перечитывает текущую конфигурацию. При включении Continuous Tuner firmware отключает ступени DPS. Поведение прямого REST-вызова относительно перезапуска нужно сверить на тестовом ASIC; поведение интерфейса Braiins Toolbox не переносится автоматически на REST API.

## Защита побочных эффектов

- Каждая массовая операция начинает с отдельного фиксированного по размеру прокручиваемого окна подтверждения; в списке выводится ограниченный образец выбранных устройств и их целевых параметров, остальные учитываются в общем количестве. Для DPS preview перечисляет только Normal-устройства и указывает количество пропущенных устройств. Кнопка отказа/закрытие крестиком доступны при любом размере выборки.
- Pool profile меняет существующую группу только когда на устройстве найдена ровно одна группа. При отсутствии или множестве групп запись отклоняется до появления UI для явного выбора. Существующая стратегия группы сохраняется.
- API read model не возвращает pool password; заполненные пароли отправляются как новые значения. Если поле пустое, в запрос уходит пустой пароль. Пароли пулов видны в редакторе, не сохраняются и не включаются в предпросмотр; не применяйте профиль с неуказанными секретами, если пул требует пароль.
- Ответ успешной записи не считается конечным доказательством: tuner type, configured Target/DPS/Cooling и pool URL/worker перечитываются; неполный read-back отмечает устройство как неподтверждённое.
- Таймаут/сетевая ошибка означает неопределённый результат операции, не автоматический retry.
- В `HttpRequestException` не добавляются request body, пароль или token.

## Границы прототипа

Пока реализованы Braiins REST, ввод IP-целей, live-инвентаризация, tuner mode change, массовый configured Target, DPS на выбранных Normal tuner устройствах, cooling mode/температуры/вентиляторы/pause mode и обновление одной существующей pool group, per-device результат, а также WPF main screen и отдельное окно Miner Login. Нет gRPC, legacy CGMiner transport, firmware flashing, stock firmware/других брендов, профилей сохранения, rollback, параллельной отмены очереди, installer/signing, централизованного облачного доступа, и формально подтверждённого primary/backup failover. Применение на разных аппаратных моделях следует сначала испытать на тестовых ASIC.

## Официальные источники

- Braiins OS 26.11 release notes: https://academy.braiins.com/braiins-os/whats-new
- Continuous Tuner и взаимодействие с DPS: https://academy.braiins.com/braiins-os/continuous-tuning
- Braiins Public REST OpenAPI: https://developer.braiins-os.com/latest/openapi.html
- Официальная схема stats: https://raw.githubusercontent.com/braiins/bos-plus-api/main/proto/bos/v1/miner.proto
- Официальная схема fan state: https://raw.githubusercontent.com/braiins/bos-plus-api/main/proto/bos/v1/cooling.proto
- Официальная схема tuner target/state: https://raw.githubusercontent.com/braiins/bos-plus-api/main/proto/bos/v1/performance.proto
- Официальная protobuf-схема miner details (`miner_identity.miner_model` и system uptime): https://github.com/braiins/bos-plus-api/blob/main/proto/bos/v1/miner.proto
- Официальные protobuf pool contract: https://github.com/braiins/bos-plus-api/blob/main/proto/bos/v1/pool.proto
- Официальные protobuf tuner/performance contract: https://github.com/braiins/bos-plus-api/blob/main/proto/bos/v1/performance.proto
- Версии Public API ↔ Braiins OS: https://github.com/braiins/bos-plus-api
