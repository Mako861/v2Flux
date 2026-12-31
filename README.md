<div align="center">

<img src="docs/assets/logo.png" alt="v2Flux logo" width="112" />

# v2Flux

**Модификация [v2RayN](https://github.com/2dust/v2rayN) на Avalonia Desktop с интерфейсом Flux Orbit, шифрованием хранилища и управляемой связкой Mihomo (TUN + правила) → Xray (соединения).**

<p>
  <strong>Русский</strong> · <a href="README.en.md">English</a>
</p>

<p>
  <a href="https://github.com/Mako861/v2Flux/releases/latest"><img src="https://img.shields.io/github/v/release/Mako861/v2Flux?label=release" alt="Latest release" /></a>
  <img src="https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-0078D4" alt="Platforms: Windows | Linux | macOS" />
  <img src="https://img.shields.io/badge/base-v2RayN-5B6CF9" alt="Base: v2RayN" />
  <img src="https://img.shields.io/badge/.NET-10%20%7C%20Avalonia%2012-512BD4" alt=".NET 10 | Avalonia 12" />
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Mako861/v2Flux" alt="License: GPL-3.0" /></a>
</p>

<p>
  <a href="#скачивание-и-быстрый-старт">Скачать</a> ·
  <a href="#ключевые-возможности">Возможности</a> ·
  <a href="#как-это-работает">Как работает</a> ·
  <a href="#безопасность-данные-и-совместимость">Безопасность</a> ·
  <a href="#сборка-из-исходников-и-тесты">Сборка</a> ·
  <a href="#базовый-проект-компоненты-и-лицензия">Лицензия</a>
</p>

<table align="center">
  <tr>
    <td align="center">
      <img src="docs/assets/preview-dark.png" alt="v2Flux – тёмная тема" width="440" />
      <br /><sub>Тёмная тема (Flux Orbit)</sub>
    </td>
    <td align="center">
      <img src="docs/assets/preview-light.png" alt="v2Flux – светлая тема" width="440" />
      <br /><sub>Светлая тема (Flux Orbit)</sub>
    </td>
  </tr>
</table>

</div>

---

## О проекте и отличия от v2RayN

**v2Flux** – модификация (дополнение) клиента [v2RayN](https://github.com/2dust/v2rayN), ориентированная на удобный режим **TUN-only** и управляемые подписки. Для таких подписок `Xray` отвечает за подключение к серверам (основное ядро по умолчанию), а `Mihomo` поднимает TUN-интерфейс, применяет правила маршрутизации и отдаёт статистику трафика.

| Возможность | v2Flux | Базовый v2RayN |
| --- | --- | --- |
| Интерфейс | Flux Orbit (Avalonia Desktop, RU/EN, 6 тем + системная, компактный режим, окно трея) | Классический Avalonia / WPF |
| Связка ядер (managed) | `Mihomo` (TUN + правила + статистика) → `Xray` (прямой выход или fallback `SOCKS5`) | Одно выбранное ядро |
| Хранилище и секреты | `SQLCipher` для `guiNDB.db`, `AES-256-GCM` для кастомных профилей, ключ защищён ОС, конфиги Xray в `stdin:` | Открытый SQLite и файлы конфигов |
| Kill Switch и защита от обхода | Трёхрежимный (`Off` / `TunnelOnly` / `Strict`) на уровне ОС (`WFP` / `nftables` / `pf`), Anti-Bypass по умолчанию, обязательные правила и проверка подписей процессов | Не предусмотрен |
| Обновления | Встроенное обновление с GitHub (`AmazTool`), локальный ZIP и `.dmg`/`.zip` для macOS (с синхронизацией ядер `BundleBinSync`) | Встроенное обновление с GitHub |
| Релизный канал | Windows, Linux и macOS (`x64` / `arm64`), только Avalonia Desktop | Windows, Linux, macOS, WPF, WebAPI |

---

## Ключевые возможности

### Интерфейс и удобство
- **Темы оформления:** 6 встроенных тем (`V2Flux`, `V2FluxLight`, `SimpleGrayDark`, `SimpleGrayLight`, `Midnight`, `Graphite`) плюс автоподстройка под систему (`FollowSystem`), полная локализация RU/EN, единый `WindowChrome`.
- **Компактный режим, окно трея и защита от случайного выключения:** минималистичный вид окна, быстрый popup в трее (TUN, `Rules`/`Global`, выбор подписки и сервера, снятие Kill Switch) и подтверждение отключения TUN.
- **Переключение в один клик:** смена сервера без пересоздания TUN (режим «только двойной клик» доступен в настройках).
- **Проверка серверов и мониторинг:** батчевый пинг, управляемый спидтест, просмотр активных правил и раздел «Мониторинг → Изоляция приложений».
- **Поддержка macOS:** нативные элементы окна (`WindowDecorations.Full`), верхняя панель меню и динамический `utun`.

### Маршрутизация и правила
- **Режим TUN-only:** стеки `system` (по умолчанию), `mixed` и `gvisor`, `find-process-mode: strict`.
- **Прямой выход Xray:** трафик идёт мимо Mihomo с авто-переключением при смене `Wi-Fi ↔ LAN` (fallback – локальный аутентифицированный `SOCKS5` с UDP).
- **Конвертер `Xray → Mihomo`:** консервативное преобразование без угадывания (все 23 типа правил, `sourcePort`, `sourceIP`, встроенные `ext` geo).
- **Пользовательские правила и правила перед `Global`:** выбор запущенного процесса с иконками, черновики, точки вставки `USER_UP_RULES` / `USER_DOWN_RULES`, а также отдельные правила перед `Global` с опцией сохранения `REJECT`-правил подписки.

### Безопасность и приватность
- **Шифрование БД:** `guiNDB.db` полностью защищена через `SQLCipher` (автоматическая in-place миграция при первом запуске).
- **Шифрование профилей и ключей:** кастомные файлы профилей в `AES-256-GCM` (`V2FXENC2`) и защита мастер-ключа `guiConfigs/v2flux.key` средствами ОС.
- **Минимум секретов на диске:** runtime-конфиги Xray передаются в память через `stdin:`; временный конфиг Mihomo удаляется сразу после старта.
- **Трёхрежимный Kill Switch и Anti-Bypass (`Off` / `TunnelOnly` / `Strict`):** в режиме `TunnelOnly` (по умолчанию) системный фильтр (`WFP` / `nftables` / `pf`) блокирует выход приложений мимо активного TUN; режим `Strict` дополнительно блокирует весь исходящий трафик при сбое ядер или потере TUN (опция доступа к LAN с блокировкой DNS/DoT 53/853, сохранение DHCP).
- **Маскирование и защита от обхода:** скрытие секретов (включая `IPv4:port`, `[IPv6]:port` и YAML-ключи) в логах и просмотре конфигов; встроенные правила системной защиты и подписанный манифест, проверка цифровых подписей процессов (включена по умолчанию), мониторинг сетевых событий `WFP` на Windows, журнал срабатываний в «Мониторинг → Изоляция приложений», окно сервисных настроек и усиленные ACL на файлы и ключи.

### Обновления и подписки
- **Гибкое обновление:** встроенное обновление с GitHub Releases и установка из локального ZIP-архива.
- **Автообновление подписок:** настраиваемый интервал проверки и напоминания об истечении срока действия.
- **Два режима подписок:** управляемый режим `v2Flux` и классический режим `v2RayN`.
- **Диагностика:** встроенный буфер событий рантайма и вывода валидатора ядер с понятным показом причин ошибок.

---

## Скачивание и быстрый старт

Актуальные сборки публикуются на странице [релизов v2Flux на GitHub](https://github.com/Mako861/v2Flux/releases/latest). В архивы уже входят ядра (`Xray`, `Mihomo`), базы `geodata` и `.NET runtime`.

| Платформа / Platform | Скачать / Download |
| --- | --- |
| Windows x64 | [Download v2Flux for Windows x64](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-windows-64-desktop.zip) |
| Windows arm64 | [Download v2Flux for Windows arm64](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-windows-arm64-desktop.zip) |
| Linux x64 | [Download v2Flux for Linux x64](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-linux-64.zip) |
| Linux arm64 | [Download v2Flux for Linux arm64](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-linux-arm64.zip) |
| macOS Apple Silicon (DMG) | [Download v2Flux for macOS arm64 (DMG)](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-macos-arm64.dmg) |
| macOS Intel (DMG) | [Download v2Flux for macOS x64 (DMG)](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-macos-64.dmg) |
| macOS Apple Silicon (ZIP) | [Download v2Flux for macOS arm64 (ZIP)](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-macos-arm64.zip) |
| macOS Intel (ZIP) | [Download v2Flux for macOS x64 (ZIP)](https://github.com/Mako861/v2Flux/releases/latest/download/v2Flux-macos-64.zip) |
| Контрольные суммы / Checksums | [SHA256SUMS.txt](https://github.com/Mako861/v2Flux/releases/latest/download/SHA256SUMS.txt) / [SHA256SUMS-macos.txt](https://github.com/Mako861/v2Flux/releases/latest/download/SHA256SUMS-macos.txt) |

**Быстрый старт:**
1. Скачайте и распакуйте архив для своей ОС и архитектуры в отдельную папку (на Linux сохраняйте права на исполнение).
2. Запустите `v2Flux.exe` (Windows) или `./v2Flux` (Linux).
3. Импортируйте подписку, выберите сервер и включите TUN.

**macOS (13.6+):** установите `.dmg` в `/Applications` или распакуйте `.zip`, затем один раз снимите карантин командой `xattr -cr`. Подробности (включая разрешения macOS 15+, `utun` и `pf`) – в [docs/MACOS.md](docs/MACOS.md).

> [!IMPORTANT]
> **Права администратора (Windows):** запускайте `v2Flux.exe` от имени администратора – это необходимо для создания TUN-интерфейса и работы Kill Switch.

**Обновление:** через встроенную проверку обновлений в приложении (`AmazTool`) или установкой из локального ZIP-архива.

> [!CAUTION]
> **Не запускайте рядом с другими прокси-клиентами:** одновременная работа `v2Flux` с другими VPN/прокси-клиентами (например, `v2RayN`, `Clash Verge` и аналогичными) неприемлема из-за конфликта ядер, TUN-адаптеров и портов. Перед запуском `v2Flux` полностью закройте другие клиенты.

`WPF` (`v2rayN.Windows`) и `WebAPI` **не входят** в этот релизный канал.

> [!WARNING]
> **Подпись сборок:** релизы для Windows/Linux **не подписаны** сертификатами Authenticode / GPG (на Windows Defender SmartScreen может показывать предупреждение о неизвестном издателе), а сборки для macOS используют **ad-hoc подпись** без нотаризации Apple. Файлы `SHA256SUMS.txt` и `SHA256SUMS-macos.txt` подтверждают только целостность байтов, но не криптографическую подлинность автора.

---

## Как это работает

```mermaid
flowchart LR
    Apps["Приложения ОС"] --> Tun["TUN (Mihomo)<br/>правила и статистика"]
    Tun -->|"DIRECT-правило"| Direct["Прямой выход"]
    Tun -->|"PROXY-правило"| Xray["Xray<br/>(основное ядро)"]
    Xray -->|"По умолчанию (DirectXrayEgress)"| Nic["Физический интерфейс<br/>(sockopt.interface)"]
    Xray -.->|"Fallback, если адаптер не найден"| Socks["Локальный SOCKS5<br/>(v2fl-protect, UDP)"]
    Socks -.-> Nic
```

<details>
<summary><b>Подробности работы и значения по умолчанию</b></summary>

- **Hot-switch без падения TUN:** при совместимом TUN переключение профиля перезапускает только `Xray`, а `Mihomo` обновляется через `PUT /configs` без пересоздания сетевого адаптера (при сбое выполняется полный reload).
- **Смена сети (`Wi-Fi ↔ LAN`):** `NetworkInterfaceWatcher` отслеживает смену активного физического адаптера (debounce 1.5 с) и перепривязывает `Xray` через `hot-switch`.
- **Дефолты TUN/DNS:** `stack: system` (доступны также `mixed`, `gvisor`), `find-process-mode: strict`, `DirectDnsForDirectRules = true` (прямой DNS для `DIRECT`-правил; при `false` весь DNS проксируется), **IPv6 выключен по умолчанию** и включается только явно.
- **Совместимость с Xray 26.12+:** устаревшие массивы `settings.vnext` / `settings.servers` автоматически приводятся к плоскому формату `settings`.
- **Правила подписок:** исходный ответ подписки не перезаписывается; пользовательские правила хранятся отдельно и вставляются на маркеры (`USER_UP_RULES` / `USER_CUSTOM_RULES` / `USER_DOWN_RULES`).

</details>

Спецификация подписки: [Формат Xray-подписки для v2Flux](docs/xray-subscription-format.md) и пример маршрутизации [v2flux-xray-routing.example.json](docs/examples/v2flux-xray-routing.example.json).

---

## Безопасность, данные и совместимость

- **Шифрование данных:** БД `guiNDB.db` полностью зашифрована через **`SQLCipher`**; кастомные файлы профилей в `guiConfigs/` шифруются **`AES-256-GCM`** (`V2FXENC2`).
- **Мастер-ключ и ACL:** хранится в `guiConfigs/v2flux.key` и защищается средствами ОС – Windows `DPAPI` + SYSTEM App-Bound broker (с автообновлением формата до `V2FXSID2`), Linux `SO_PEERCRED` broker / Secret Service / machine-bound fallback (с фильтрацией опасных переменных окружения), macOS Keychain (`Security.framework`) + app-binding. Доступ к чувствительным файлам и ключам ограничен через ACL (`FileAclHelper`).
- **Без лишних секретов на диске:** runtime-конфиги `Xray` передаются через `stdin:`; `binConfigs/configPre.json` (`Mihomo`) удаляется сразу после старта и при остановке пары. Экспорт диагностики маскирует чувствительные поля, но перед публикацией логов всегда проверяйте их вручную.
- **Запрет двойного запуска:** сохранён `Mutex("v2rayN")`, чтобы старый `v2rayN.exe` и новый `v2Flux.exe` не работали с одной папкой данных одновременно.

> [!IMPORTANT]
> **Совместимость базы данных**
> При первом запуске открытая `guiNDB.db` автоматически мигрируется в **`SQLCipher`** на месте (in-place). После миграции база **больше не открывается** обычным `v2RayN` и старыми версиями клиента. Если переносите существующую папку данных, заранее сделайте резервную копию.

**Режимы и ограничения Kill Switch (`Off` / `TunnelOnly` / `Strict`):**
- **`TunnelOnly` (по умолчанию, Anti-Bypass):** пока активен TUN, системный фильтр (`WFP` / `nftables` / `pf`) блокирует попытки программ выйти мимо туннеля и фиксирует их в «Мониторинг → Изоляция приложений» (на Windows в первые ~15 с старые сокеты отсекаются тихо).
- **`Strict`:** включает Anti-Bypass и дополнительно блокирует весь исходящий трафик (`fail-closed`) при сбое ядер или потере TUN (с опцией доступа к LAN; порты DNS/DoT `53` и `853` всё равно блокируются).
- **`Off`:** системная фильтрация выключена; при сбое интерфейс явно предупреждает о переходе в `DIRECT`.
- **Ограничения:** на Windows динамическая сессия `WFP` снимается при аварийном завершении процесса (`fail-open`); на Linux исключение для ядер требует `UID 0` и метку `0x563246`; на macOS используется `pf` (`sudo` / `pfctl`); защита покрывает только **управляемые** (managed) профили.

---

## Сборка из исходников и тесты

**Требования:** `.NET SDK 10`, `Python 3.11+` (для скриптов сборки/публикации релизов).

```bash
# Сборка продуктового решения (без WPF и WebAPI)
dotnet build v2rayN/v2Flux.slnx -c Release

# Автотесты
dotnet test --project v2rayN/ServiceLib.Tests -c Release
dotnet test --project v2rayN/V2Flux.Tests -c Release
dotnet test --project v2rayN/V2Flux.UiTests -c Release
python3 -m unittest discover -s scripts/release -p 'test_*.py'

# Тестовый пакет Windows x64 -> artifacts/release/test-win-x64/
python3 scripts/release/build.py --test
```

Подробная инструкция по выпуску, тегам, сборке 4 платформ и публикации – в [scripts/release/README.md](scripts/release/README.md).

---

## Базовый проект, компоненты и лицензия

**v2Flux** является модификацией [v2RayN](https://github.com/2dust/v2rayN).

- [v2RayN](https://github.com/2dust/v2rayN) – базовый клиент
- [Xray-core](https://github.com/XTLS/Xray-core) – основное ядро соединений
- [Mihomo](https://github.com/MetaCubeX/mihomo) – ядро TUN, маршрутизации и статистики
- [Avalonia UI](https://avaloniaui.net/) – кроссплатформенный UI-фреймворк

Распространяется под лицензией **[GPL-3.0](LICENSE)** (как и базовый проект `v2RayN`).
