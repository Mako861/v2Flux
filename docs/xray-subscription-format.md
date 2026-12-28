# Формат Xray-подписки для v2Flux

Спецификация управляемой JSON-подписки, которую понимает **v2Flux** (`XrayPayloadParser`, `XrayConfigAdapter`, `XrayRuleConverter`, `SubscriptionHeaderParser`).

- Полный пример маршрутизации (все 23 типа правил Mihomo): [examples/v2flux-xray-routing.example.json](examples/v2flux-xray-routing.example.json).

---

## 1. Запрос и `User-Agent`

Режим подписки определяет заголовок `User-Agent`:

| Режим | `User-Agent` | Поведение |
| --- | --- | --- |
| Управляемый (`v2Flux`) | `v2Flux/<версия>` | Связка `Mihomo (TUN + правила) → Xray (соединения)` |
| Классический (`v2RayN`) | `v2rayN/<CoreVersion>` | Штатная логика `v2RayN` (или свой `UserAgent` профиля) |

---

## 2. Поддерживаемые HTTP-заголовки ответа

| Заголовок | Формат | Назначение |
| --- | --- | --- |
| `Profile-Title` | Текст или `base64:<...>` | Название подписки (если пользователь не задал своё) |
| `Announce` | Текст или `base64:<...>` | Объявление / заметка подписки |
| `Profile-Web-Page-Url` | URL | Ссылка на личный кабинет |
| `Support-Url` | URL | Ссылка на поддержку |
| `Profile-Update-Interval` | Целое число (часы, `> 0`) | Интервал автообновления (если пользователь не менял его вручную) |
| `Subscription-Userinfo` | `upload=...; download=...; total=...; expire=...` | Трафик (байты) и срок действия (Unix-секунды) |
| `Xray-Tun-Mtu` | – | Намеренно игнорируется политикой клиента |

---

## 3. Структура JSON-ответа

Ответ может быть **одним JSON-объектом** (один профиль) или **JSON-массивом объектов** (несколько профилей). Невалидные элементы массива пропускаются с предупреждением.

### Поля верхнего уровня профиля

| Поле | Обязательно | Описание |
| --- | --- | --- |
| `remarks` (`remark`, `ps`) | Нет | Отображаемое имя сервера |
| `outbounds` | Да | Массив outbound; **`outbounds[0]`** – основной прокси-сервер |
| `routing` | Нет | Объект маршрутизации Xray (`domainStrategy`, `rules`) |
| `inbounds`, `log` | – | Заменяются клиентом (внутренний bridge inbound и `loglevel: warning` без файлов) |
| `env`, `api`, `metrics`, `stats`, `reverse` | – | Удаляются из конфига подписки |

### Требования к `outbounds`

- `outbounds[0]` обязан иметь непустое поле `protocol` (если `tag` не указан, подставляется `"proxy"`).
- `outbounds[0]` **не может** быть служебным протоколом: `freedom`, `blackhole`, `dns`.
- Запрещены legacy `proxySettings` на основном outbound и `downlink` в `streamSettings` любого outbound (адаптация отклоняется ради защиты от обхода egress-контроля).
- Поддерживается **плоский формат `settings`** (`Xray 26.12+`); устаревшие массивы `settings.vnext` (`vless`/`vmess`) и `settings.servers` (`trojan`/`shadowsocks`/`socks`/`http`) автоматически преобразуются в плоский вид.
- Вторичные outbound сохраняются (например, для `observatory` / балансировки) и также получают защиту выхода.

---

## 4. Маршрутизация (`routing`) и маркеры пользовательских правил

### `routing.domainStrategy`
- `AsIs` (или отсутствует) – IP-правила не резолвят домены (`no-resolve`).
- `IPOnDemand` – резолвинг при проверке IP-правила.
- `IPIfNonMatch` – двухпроходная логика: сначала `no-resolve`, затем копии IP-правил для второго прохода (если нет безусловного catch-all `network: "tcp,udp"`).

### Поддерживаемые поля правил `routing.rules[]`
`ruleTag`, `type`, `outboundTag`, `domain`, `ip`, `sourceIP` (алиас `source`), `port`, `sourcePort`, `network`, `process`, `inboundTag`.

- `outboundTag`: основной тег прокси (`proxy` или тег `outbounds[0]`), `direct` или `block`.
- `routing.script` и `routing.balancers` **не конвертируются** – срабатывает безопасный откат к `MATCH → proxy` (`fail-closed`).

### Маркеры вставки пользовательских правил (`ruleTag`)

| `ruleTag` (подстрока, без учёта регистра) | Назначение |
| --- | --- |
| `USER_UP_RULES` | Точка вставки приоритетных пользовательских правил (например, перед основными правилами) |
| `USER_DOWN_RULES` | Точка вставки нижних пользовательских правил (обычно перед catch-all) |
| `USER_CUSTOM_RULES` | Устаревший единый маркер (поддерживается также диапазон `START`/`END`) |

> [!NOTE]
> Пользовательские правила хранятся отдельно и не перезаписываются при обновлении подписки. Если маркер не найден, правила добавляются в безопасную позицию перед финальным `MATCH`.

---

## 5. Минимальный пример полной JSON-подписки

```json
[
  {
    "remarks": "DE Frankfurt – VLESS",
    "outbounds": [
      {
        "tag": "proxy",
        "protocol": "vless",
        "settings": {
          "address": "server.example.com",
          "port": 443,
          "id": "00000000-0000-0000-0000-000000000000",
          "encryption": "none"
        },
        "streamSettings": {
          "network": "tcp",
          "security": "reality"
        }
      },
      { "tag": "direct", "protocol": "freedom" },
      { "tag": "block", "protocol": "blackhole" }
    ],
    "routing": {
      "domainStrategy": "IPIfNonMatch",
      "rules": [
        {
          "type": "field",
          "ruleTag": "USER_UP_RULES",
          "domain": ["full:v2fl-user-up-rules.invalid"],
          "outboundTag": "proxy"
        },
        {
          "type": "field",
          "domain": ["geosite:private"],
          "outboundTag": "direct"
        },
        {
          "type": "field",
          "ip": ["geoip:private"],
          "outboundTag": "direct"
        },
        {
          "type": "field",
          "ruleTag": "USER_DOWN_RULES",
          "domain": ["full:v2fl-user-down-rules.invalid"],
          "outboundTag": "proxy"
        },
        {
          "type": "field",
          "network": "tcp,udp",
          "outboundTag": "proxy"
        }
      ]
    }
  }
]
```

Расширенный пример со всеми формами `domain`, `ip`, `sourceIP`, `port`, `sourcePort`, `process`, отрицанием и составными правилами смотрите в [examples/v2flux-xray-routing.example.json](examples/v2flux-xray-routing.example.json).
