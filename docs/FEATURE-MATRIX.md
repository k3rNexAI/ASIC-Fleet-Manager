# Матрица возможностей

| Возможность | ASIC Fleet Manager сейчас | Следующие этапы |
|---|---|---|
| Windows 10/11 desktop | WPF на .NET 10, светлый BTC Tools-подобный интерфейс; read-only bindings заданы явно как OneWay; assembly/file version 0.4.2 | Подпись/installer |
| Braiins REST scan | Редактор нескольких включаемых диапазонов, IPv4/CIDR/сокращённый end IP; список диапазонов, concurrency 1–512 (по умолчанию 64), timeout 3–15 s и Only Success сохраняются локально; bounded workers, cancel, только ручное задание сети | подробные board metrics/errors, экспорт |
| Выбор устройств | Single, Ctrl/Shift multi-select, Select All/Clear | сохранённые группы выборки и фильтры |
| Массовый tuner | Continuous/Normal, capability gate, ограниченное по высоте прокручиваемое preview показывает образец до 8 устройств, confirmation/cancel всегда доступны; verification для выбранных ASIC | профили targets/DPS; только после API contract tests |
| Пулы | три независимых строки URL/worker prefix/password (пароль показан открыто только в поле ввода, не сохраняется); для каждого ASIC worker suffix `XxY` (без точки) формируется из двух последних октетов IP; parser принимает документированный top-level array и `pool_groups` wrapper; таблица динамически показывает каждую пару `Pool N` / `Worker N` из всех групп; запись — в единственную существующую группу с preview/read-back | сохранённые profile presets и проверенная семантика failover |
| Очередь | ограниченные worker-ы, результаты на каждый ASIC; отмена сканирования; пакетные операции по выбранным строкам | retry после повторного чтения, импорт списка targets |
| Безопасность | Miner Login в отдельном окне настроек; пароль ASIC скрыт, пароли пулов открыты в поле ввода, но секреты не сохраняются/не логируются | Windows Credential Manager, отдельный секретный профиль |
| Инвентаризация | таблица IP/статус/модель из `miner_identity.miner_model`/версия/тюнер, hashrate 5m и real-time в TH/s (рост зелёный, снижение красный), target (W или TH/s), приблизительное потребление (W), работающие fans/все fans, Elapsed, динамические пары `Pool N` / `Worker N`; независимое управление видимостью URL и worker колонок, размером шрифта (8–20) с адаптивной высотой строк и форматами; центрирование кнопок и ячеек; копирование ячеек, изменение порядка столбцов, горизонтальный скролл; многоуровневая сортировка | расширенная диагностика, платы, логи |
| Сканирование и таблица | компактная toolbar Scan/Stop/Settings; закреплённый первый пункт Select All внутри списка диапазонов; `+` / `−` в заголовке диапазонов; ограниченная высота верхней панели; кнопки «Все / Онлайн / Ошибки / Выбрано» одновременно показывают счётчики и фильтруют таблицу; разделы Pools/Target/Tuner/Cooling стоят вертикально сбоку в одинаковых по размеру кнопках; выбор строк диапазона следует за курсором и одиночным кликом; table/scan options сохраняются локально без секретов | экспорт таблицы и профили отображения |
| Live-метрики | `GET /api/v1/miner/stats`, hashrate 5m, `last_5s` и approximate consumption обновляются каждые 10 секунд с лимитом 8 запросов одновременно; monitoring checkbox отключает опрос и оставляет последние last_5s и consumption; каждое новое значение сравнивается с предыдущим и подсвечивается по направлению; Elapsed показывает uptime системы из `system_uptime_s` (поддерживается legacy `system_uptime`) и не подменяется временем работы bosminer | настраиваемый период обновления и дополнительные метрики |
| Блоки настроек | вкладки «Пулы», «Target», «Тюнер», «Охлаждение»; tuner control расположен во вкладке «Тюнер»; target берётся из конфигурации тюнера, fan state читается через Braiins API; scan использует последовательные запросы и ограниченный timeout optional cooling read, записи target/cooling не реализованы | подключить контрактно проверенные Target и cooling write API |
| Копирование пулов | перенос URL/worker с одного выбранного ASIC в редактор, IP-суффикс worker снимается; пароли очищаются, поскольку API их не возвращает | безопасное хранение паролей профилей |
| ASIC Web UI | двойной клик по строке открывает `http://<IPv4>/` в браузере по умолчанию; credentials не передаются | настраиваемый протокол/порт и проверка web-порта |
| Braiins Toolbox parity | ограниченная часть: discovery, tuner, pools | firmware, miner actions, cooling, advanced settings, logs, CLI |
| BTC Tools parity | светлая компоновка, IP range editor с enable/disable строк, комментариями/метками, мультивыбором ASIC, Scan/Stop, progress и Only Success | иерархические группы диапазонов, мониторинг/refresh, worker-шаблоны, CSV import/export |
| Другие производители/stock firmware | не включены | отдельные transport adapters и безопасные capability checks |

## Решения для следующего релиза

1. Проверить изменение tuner type и restart/apply semantics на тестовом майнере с BOS 26.11 и ещё одной моделью.
2. Проверить, как Braiins OS интерпретирует порядок pools внутри группы, включая фактическое переключение после отказа primary endpoint. Пока что «backup» — ярлык/порядок отправки, не гарантия failover.
3. Добавить автоматизированные контрактные тесты на fake API: login, unsupported Continuous, timeout после записи, сохранение стратегии, response omitting password.
4. Реализовать сохранение профилей без паролей либо шифрованное хранение с Windows Credential Manager.
5. После успешных Windows 10/11 device tests — рассмотреть ARM64, installer и цифровую подпись.
