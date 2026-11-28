# Матрица возможностей

| Возможность | ASIC Fleet Manager сейчас | Следующие этапы |
|---|---|---|
| Windows 10/11 desktop | WPF на .NET 10, светлый BTC Tools-подобный интерфейс; read-only bindings заданы явно как OneWay; assembly/file version 0.3.8 | EXE publish, подпись/installer |
| Braiins REST scan | Редактор нескольких включаемых диапазонов, IPv4/CIDR/сокращённый end IP; bounded workers, cancel, concurrency 8–64, timeout 3–15 s, Only Success, bounded local-network import | подробные board metrics/errors, экспорт |
| Выбор устройств | Single, Ctrl/Shift multi-select, Select All/Clear | сохранённые группы выборки и фильтры |
| Массовый tuner | Continuous/Normal, capability gate, preview и verification для выбранных ASIC | профили targets/DPS; только после API contract tests |
| Пулы | три независимых строки URL/worker prefix/password; для каждого ASIC worker suffix `XxY` (без точки) формируется из двух последних октетов IP; parser принимает документированный top-level array и `pool_groups` wrapper; таблица динамически показывает каждую пару `Pool N` / `Worker N` из всех групп; запись — в единственную существующую группу с preview/read-back | сохранённые profile presets и проверенная семантика failover |
| Очередь | ограниченные worker-ы, результаты на каждый ASIC; отмена сканирования; пакетные операции по выбранным строкам | retry после повторного чтения, импорт списка targets |
| Безопасность | Miner Login в отдельном окне настроек; пароли в `PasswordBox`, секреты не сохраняются/не логируются | Windows Credential Manager, отдельный секретный профиль |
| Инвентаризация | базовая таблица адрес/статус/модель/версия/тюнер и динамические пары колонок `Pool N` / `Worker N`; без столбца pool group; многоуровневая сортировка с `Shift`+клик и отображением направления/приоритета | расширенная диагностика, хэшрейт, платы, логи |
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
