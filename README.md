# ASIC Fleet Manager

Отдельное Windows desktop-приложение для управления Braiins OS ASIC в локальной сети. Стек: C# / .NET 10 / WPF. Код разделён на доменную модель и сетевой сервис в `AsicFleetManager.Core`, WPF presentation/UI в `AsicFleetManager`, и тестируемые service boundaries. Не является веб-сайтом и не встраивается в существующий Node.js ASIC ToolBox.

## Текущий вертикальный срез

- Светлый компактный WPF-интерфейс с компоновкой по примеру BTC Tools: диапазоны слева, настройки и запуск сканирования сверху, таблица устройств в основной области.
- Исправлен startup crash в WPF: значения прогресса, счётчиков и результатов, доступные только для чтения, явно привязаны в режиме `OneWay`.
- Сканирование через отдельный список IP-диапазонов: добавить/удалить строку, включить или отключить её, задать метку/подсеть. Поддерживаются IPv4, CIDR, полный диапазон и сокращённый конечный октет (например, `192.168.1.100~120`); пустой список безопасно не сканируется.
- Автоимпорт активных частных IPv4-подсетей /20–/32; импорт не запускает сканирование. Для защиты от случайного широкого сканирования максимум диапазона — 4096 адресов.
- Сканирование можно остановить. Настраиваются параллельность (8/16/32/64, по умолчанию 32) и тайм-аут одного ASIC (3/5/7/10/15 секунд, по умолчанию 5). Фильтр **Only Success Miners** скрывает адреса без ответа. Worker-ы ограничены количеством и обновляют UI пакетами.
- Таблица с firmware, моделью, tuner type и существующей группой пулов.
- Кнопка «Открыть» в строке ASIC запускает `http://<IPv4>/` в браузере по умолчанию; учётные данные в URL не подставляются, пользователь входит в интерфейс вручную.
- Выбор нескольких строк устройств привычными для BTC Tools кликом, `Ctrl`+клик и `Shift`+клик; доступны команды «Выбрать все» и «Снять выбор».
- Массовая настройка Continuous/Normal Tuner только для выбранных ASIC, у которых API объявил поддержку. Перед записью появляется предпросмотр, а Continuous Tuner показывает предупреждение о DPS. Результат подтверждается повторным чтением.
- Профиль с основным и несколькими резервными Stratum URL (по одному на строку, общий worker/password); применение к выбранным ASIC только если устройство имеет ровно одну существующую группу пулов. При нуле или нескольких группах запись останавливается. Перед записью показывается preview, после — read-back проверки URL/worker.
- Управляющая очередь ограничена четырьмя одновременными операциями. Ошибка или тайм-аут одного ASIC не блокирует остальные; интерфейс считает неподтверждённые ответы отдельной ошибкой.
- Пароль майнера и пароли пулов вводятся в маскированные поля, не сохраняются и не попадают в результирующие сообщения.

## Важное ограничение пулов

Braiins Public API моделирует пулы как список внутри pool group и предоставляет стратегии распределения group quota/fixed-share-ratio. Проверенные публичные схемы не определяют отдельные поля `primary`, `backup` или `priority`, а также не формулируют контракт failover. Поэтому приложение отправляет endpoint-ы в введённом порядке и прямо предупреждает: порядок записи сам по себе не является подтверждённой гарантией failover. Проверьте поведение на тестовом майнере и конкретной версии прошивки до массового применения.

## Сборка и запуск на Windows 10/11

Установить [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), затем из каталога проекта выполнить:

```powershell
dotnet build .\src\AsicFleetManager\AsicFleetManager.csproj -c Release
```

Для одного self-contained EXE x64:

```powershell
dotnet publish .\src\AsicFleetManager\AsicFleetManager.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Ожидаемый файл: `src/AsicFleetManager/bin/Release/net10.0-windows/win-x64/publish/AsicFleetManager.exe`. Подпись кода и установщик в этом прототипе не настроены. Для ARM64 можно указать `-r win-arm64`.

## Автоматическая сборка в GitHub Actions

Workflow `.github/workflows/windows-build.yml` проверяет решение, запускает тесты и собирает self-contained EXE для Windows x64 при push в `main`, открытии pull request в `main` или вручную через вкладку **Actions → Windows x64 build → Run workflow**. Готовый `ASICFleetManager.exe` доступен в завершённом запуске как artifact `ASICFleetManager-win-x64` в течение 30 дней. Локальная папка `dist/` намеренно исключена из Git: бинарники получаются из CI, а не хранятся в репозитории.

### Публикация GitHub Release

Отправьте в репозиторий тег версии с префиксом `v` (например, `v0.3.4`). Workflow выполнит ту же сборку и тесты, затем создаст опубликованный GitHub Release с автоматически сформированными release notes и приложенным `AsicFleetManager.exe`:

```bash
git tag v0.3.4
git push origin v0.3.4
```

Для публикации нужен успешный workflow. Теги без префикса `v` релиз не создают; ручной запуск workflow и обычный push в `main` по-прежнему собирают EXE только как Actions artifact.

## Сборка из Linux для проверки

Приложение является WPF, поэтому запускать его на Linux нельзя. Но с .NET SDK и `EnableWindowsTargeting` можно восстановить Windows targeting packs и проверить компиляцию:

```bash
DOTNET_ROOT="$HOME/.dotnet" "$HOME/.dotnet/dotnet" build \
  src/AsicFleetManager/AsicFleetManager.csproj \
  -c Release -p:EnableWindowsTargeting=true
```

## Сеть и безопасность

Компьютер должен иметь маршрут до ASIC management VLAN; приложение обращается к Braiins REST по HTTP/80. Не публикуйте API майнеров в общедоступную сеть. Поскольку в типовом REST-подключении используется HTTP, выполняйте управление в доверенном сегменте/защищённой VPN-сети и ограничивайте доступ сетевыми ACL. Секреты не записываются на диск; это не заменяет учётную политику компании.

## Структура

```text
src/
  AsicFleetManager.Core/
    Domain/Models.cs
    Services/ContractsAndIpParser.cs
    Services/BraiinsRestApiClient.cs
  AsicFleetManager/
    MainWindow.xaml                 # WPF layout
    ViewModels/MainViewModel.cs     # scan, preview, per-device queue
    Infrastructure/AsyncRelayCommand.cs
```

В `docs/ARCHITECTURE.md` описаны границы слоёв, API-контракт и план расширения. `docs/FEATURE-MATRIX.md` отделяет текущую реализацию от будущих функций полного управления флотом. `docs/BTC-TOOLS-UI-REFERENCE.md` фиксирует внешний UI-ориентир и принятые решения.
