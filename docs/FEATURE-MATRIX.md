# Матрица возможностей

| Возможность | ASIC Fleet Manager сейчас | Следующие этапы |
|---|---|---|
| Windows 10/11 desktop | WPF на .NET 10, светлый BTC Tools-подобный интерфейс; read-only bindings заданы явно как OneWay; assembly/file version 0.3.10 | Подпись/installer |
| Braiins REST scan | Редактор нескольких включаемых диапазонов, IPv4/CIDR/сокращённый end IP; список диапазонов, concurrency 8–64, timeout 3–15 s и Only Success сохраняются локально; bounded workers, cancel, bounded local-network import | подробные board metrics/errors, экспорт |
| Выбор устройств | Single, Ctrl/Shift multi-select, Select All/Clear | сохранённые группы выборки и фильтры |
| Массовый tuner | Continuous/Normal, capability gate, preview и verification для выбранных ASIC | профили targets/DPS; только после API contract tests |
| Пулы | три независимых строки URL/worker prefix/password; для каждого ASIC worker suffix `XxY` (без точки) формируется из двух последних октетов IP; parser принимает документированный top-level array и `pool_groups` wrapper; таблица динамически показывает каждую пару `Pool N` / `Worker N` из всех групп; запись — в единственную существующую группу с preview/read-back | сохранённые profile presets и проверенная семантика failover |
| Очередь | ограниченные worker-ы, результаты на каждый ASIC; отмена сканирования; пакетные операции по выбранным строкам | retry после повторного чтения, импорт списка targets |
| Безопасность | Miner Login в отдельном окне настроек; пароли в `PasswordBox`, секреты не сохраняются/не логируются | Windows Credential Manager, отдельный секретный профиль |
| Инвентаризация | таблица IP/статус/модель/версия/тюнер, hashrate 5m и real-time в TH/s, Elapsed, динамические пары `Pool N` / `Worker N`; конфигурируемая видимость/формат значений; копирование ячеек, изменение порядка столбцов, горизонтальный скролл; многоуровневая сортировка | расширенная диагностика, платы, логи |
| Сканирование и таблица | кнопки включить/снять все диапазоны; настройки скана находятся в Settings; таблица и scan options автоматически сохраняются локально без секретов; строки не переносятся, доступен `Ctrl+C` и горизонтальный скролл | экспорт таблицы и профили отображения |
| Live-метрики | `GET /api/v1/miner/stats`, hashrate 5m и `last_5s` обновляются каждые 10 секунд с лимитом 8 запросов одновременно; monitoring checkbox отключает опрос и оставляет последний last_5s; Elapsed строится из uptime miner-а с fallback на uptime системы | настраиваемый период обновления и дополнительные метрики |
| Блоки настроек | вкладки «Пулы», «Target», «Тюнер», «Охлаждение»; tuner control расположен во вкладке «Тюнер»; Target/охлаждение пока только UI-заглушки без write-команд | подключить контрактно проверенные Target и cooling API |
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
