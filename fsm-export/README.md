# Выгрузка отчётов инспекций Goplant → SAP FSM (по команде)

Прототип разовой («по команде», не онлайн-трансляцией) выгрузки отчётов
инспекций из Goplant в **SAP Field Service Management** (FSM, бывш.
CoreSystems) через его публичный **Data API**.

Площадка прототипа — тестовая **TEST**, насосы `TEST_332 / 333 / 341 / 342`,
где уже заведены форма «Инспекция проточной части насоса» и маршрут.

> **Статус:** это план + каркас кода с сухим прогоном. Реального тестового
> аккаунта FSM (URL кластера, account, company, учётка) у меня пока нет,
> поэтому код ничего никуда не отправляет, пока не заданы параметры в конфиге.
> Что именно нужно от тестового аккаунта — в разделе [«Что нужно, чтобы
> запустить по-настоящему»](#что-нужно-чтобы-запустить-по-настоящему).

---

## 1. Что выгружаем из Goplant

Один завершённый обход по форме «Инспекция проточной части насоса» для одного
насоса — это одна «инспекция». Из неё берём:

| Данные инспекции | Откуда в Goplant | Куда в FSM |
|---|---|---|
| Агрегат (насос) | `assetTag` / equipment обхода (`TEST_332`…) | **Equipment** (сопоставление по `externalId`) |
| Дата/время замера | `responseDate` / `roundEndDate` | `startDateTime` / `endDateTime` активности |
| Замеры (вибрация NDE/DE, температуры, давления, расход, зазоры) | ответы формы (`responseValue` по тегам) | **UDF** на активности + текст в `remarks` |
| Наработка, моточасы | ответ формы (шаг «наработка») | **UDF** `GOPLANT_OPERATING_HOURS` |
| Оценки износа / статусы (сальник, лабиринт, ремни, performance) | ответы формы | дефект → **ServiceCall/Activity**, текст в `remarks` |
| Комментарии инспектора | `stepComments` | `remarks` активности |
| Фото | вложения шага формы (если есть) | **Attachment** (к ServiceCall/Activity/Equipment) |
| Рекомендации (из логики монитора) | расчёт `report.py` | заголовок/`remarks` ServiceCall |

«Дефект» = любой ответ, который монитор помечает жёлтым/красным или по которому
есть рекомендация (вибрация > порога, температура подшипника > 80/90, статус
сальника/ремней и т.п.). Правила порогов — те же, что в существующем мониторе
(`goplant-monitor/.../report.py`), чтобы Goplant и FSM показывали одно и то же.

Источник данных прототип принимает как **JSON-массив инспекций** (см.
`samples/goplant_report.sample.json`). Такой JSON умеет отдавать уже
существующий веб-клиент / монитор (история ответов по сайту). Отдельно тянуть
обходы из Historian API прототипу не нужно — это развязывает выгрузку в FSM от
способа сбора в Goplant.

---

## 2. SAP FSM Data API — что я выяснил по публичной документации

Источники — ниже, в разделе [«Ссылки»](#ссылки). Главное:

### 2.1 Кластеры и базовый URL

Аккаунт FSM живёт на конкретном **кластере**. Современный домен —
`*.fsm.cloud.sap` (напр. `https://eu.fsm.cloud.sap`), легаси —
`*.coresuite.com` (напр. `https://eu.coresuite.com`, `de`, `us`, `cn`).
Нужный кластер зависит от тестового аккаунта — задаётся в конфиге (`cluster_url`).

### 2.2 Авторизация (OAuth 2.0)

```
POST {cluster_url}/api/oauth2/v2/token
Authorization: Basic base64(CLIENT_ID:CLIENT_SECRET)
Content-Type:  application/x-www-form-urlencoded
Body:          grant_type=client_credentials         # серверный клиент
          или  grant_type=password&username=..&password=..   # вход пользователя
→ { "access_token": "...", "expires_in": ..., "account": .., "cluster_url": .. }
```

Любой OAuth-грант FSM требует зарегистрированного клиента (`CLIENT_ID` +
`CLIENT_SECRET`). Регистрация клиента — это админка FSM. См. раздел
[«Авторизация в обход ИБ»](#3-авторизация-в-обход-иб) — там описано, как обойти
это без доступа к админке.

### 2.3 Data API (создание/изменение объектов)

```
POST {cluster_url}/api/data/v4/{DTOName}?account={acc}&company={co}&dtos={DTOName}.{ver}
Authorization:    bearer {access_token}
Content-Type:     application/json
X-Client-ID:      goplant-fsm-export       # любой идентификатор клиента интеграции
X-Client-Version: 0.1
Body:             { ...поля DTO... }
```

- CRUD: `POST` (создать), `GET /{id}`, `PUT`, `PATCH`, `DELETE`. Изменение/
  удаление требуют актуальный `lastChanged` (оптимистичная блокировка).
- По `externalId`: те же операции с `?useExternalIds=true`.
- **Batch** (несколько объектов одним запросом, в порядке массива):
  `POST {cluster_url}/api/data/v4/actions?...` с телом
  `{ "actions": [ { "type":"CREATE","dtoName":"ServiceCall","dtoData":{…} }, … ] }`.
- **Query API** (чтение по CoreSQL):
  `GET {cluster_url}/api/query/v1?account=..&company=..&dtos=Equipment.XX&query=SELECT e FROM Equipment e`.
  Нужен, чтобы найти equipment по тегу насоса и получить его `id`/`externalId`.

> `{ver}` (версия DTO, напр. `ServiceCall.25`, `Attachment.16`) зависит от
> версии тенанта. В коде версии вынесены в конфиг — точные значения подтвердим
> на реальном аккаунте через `.../api/data/v4/` (список DTO и версий).

### 2.4 Нужные объекты (DTO) и поля

Ниже — поля, которые планируем заполнять. **Точные имена/версии полей надо
свериться с реальным тенантом** (в коде они в одном месте, `mapping.py`).

**Equipment** (агрегат = насос):
`id`, `code`, `name`, `serialNumber`, `externalId`, `businessPartner`,
`model`, `manufacturer`, `udfValues[]`. Сопоставление Goplant↔FSM — по
`externalId` (кладём туда тег насоса, напр. `TEST_332`), либо по `code`.

**ServiceCall** (заявка по дефекту/инспекции):
`id`, `code`, `subject`, `problemTypeCode`, `priority` (`LOW|MEDIUM|HIGH`),
`businessPartner`, `responsibles[]`, `status`, `type`, `startDateTime`,
`endDateTime`, `remarks`, `udfValues[]`. Оборудование к заявке привязывается
через активность (ниже) или поле-ссылку `object`.

**Activity** (работа/замер в рамках заявки):
`id`, `code`, `subject`, `type`, `status`, `equipment` (id оборудования),
`businessPartner`, `responsibles[]`, `startDateTime`, `endDateTime`,
`remarks`, `udfValues[]`, и ссылка на заявку:
`object = { "objectId": <serviceCall.id>, "objectType": "SERVICECALL" }`.

**Attachment** (фото):
`id`, `title`, `fileName`, `type` (mime), и привязка к объекту:
`objectId` + `objectType` (`SERVICECALL` / `ACTIVITY` / `EQUIPMENT`).
Бинарь фото заливается отдельным (multipart) запросом в сервис вложений —
точный путь заливки подтвердим на тенанте (в разных версиях отличается).

**UDF (моточасы и замеры)**:
UDF описывается метаданными (`UdfMeta`, сгруппированы в `UdfMetaGroup`),
значения кладутся в объект через
`udfValues: [ { "meta": {"id": <udfMetaId>}, "value": "1234", "name": "GOPLANT_OPERATING_HOURS" } ]`.
Для наработки заводим UDF `GOPLANT_OPERATING_HOURS` (число/часы) на Equipment
или Activity; для отдельных замеров — по UDF на величину, либо всё в `remarks`.

---

## 3. Авторизация в обход ИБ

Пользователь пока не хочет согласовывать с ИБ регистрацию OAuth-клиента и не
имеет доступа к админке FSM. Варианты получить токен **без админки**:

- **A. Вставка токена из интерактивного входа (по умолчанию).**
  Пользователь входит в веб-приложение SAP FSM своим логином в соседней
  вкладке, в инструментах разработчика копирует заголовок
  `Authorization: bearer …` (и `account` / `company` / кластер из запросов) и
  вставляет их в инструмент. Токен живёт **только в памяти** на время разовой
  выгрузки, никуда не сохраняется. Полностью без админки и без ИБ.

- **B. OAuth `password`-грант с «публичным» client_id.**
  Логин/пароль пользователя FSM + заранее известный client_id, который
  используют собственные приложения FSM. Это «серый», неофициальный путь:
  работает без админки, но формально это чужой клиент. Требует знать кластер и
  account. Из браузера не сработает (CORS, см. ниже) — только из Python/C#.

Оба варианта помечены в коде и здесь как **неофициальные/временные**. Правильный
путь — зарегистрированный у админов OAuth-клиент (`client_credentials`) с
согласованием ИБ. Переключение на него — это только смена параметров в конфиге,
переписывать логику не придётся.

### Важное ограничение: CORS / браузер

Существующий клиент Goplant — это статическая страница (GitHub Pages). Вызывать
Data API FSM **прямо из браузера** с этой страницы, скорее всего, не выйдет:
другой домен (CORS), а прочитать токен из сессии FSM со своей страницы нельзя
(same-origin policy). Поэтому прототип выгрузки сделан как **отдельный
инструмент на Python** (как существующий монитор), который запускается на
компьютере и обходит CORS. Веб-клиент может только готовить и показывать JSON
инспекций, который этот инструмент затем отправляет.

---

## 4. Как будет работать выгрузка (алгоритм)

1. Загрузить JSON инспекций (из веб-клиента/монитора или из файла).
2. Для каждого насоса найти **Equipment** в FSM по `externalId`/`code`
   (Query API). Нет — пометить как несопоставленный (создание equipment — по
   отдельному решению, в прототипе по умолчанию не создаём).
3. По инспекции собрать **ServiceCall** (заголовок = насос + дата + сводка
   дефектов) и одну **Activity** (замеры, наработка, комментарии).
4. Наработку и ключевые замеры положить в **UDF**, остальное — в `remarks`.
5. Фото (если есть) — как **Attachment** к активности.
6. Собрать всё в **batch** и:
   - **сухой прогон (по умолчанию):** напечатать итоговые payload’ы, ничего не
     отправлять;
   - **боевой режим:** отправить batch, вывести созданные id.

---

## 5. Каркас кода

```
fsm-export/
  README.md                     этот план
  requirements.txt
  config.example.json           шаблон конфига (кластер, account, company, версии DTO)
  samples/goplant_report.sample.json   пример входных инспекций
  fsm_export/
    config.py        загрузка конфига и параметров подключения FSM
    fsm_client.py    токен (вставка / password-грант, только в памяти), Data API CRUD+batch, сухой прогон
    mapping.py       инспекция Goplant → DTO (Equipment/ServiceCall/Activity/UDF/Attachment)
    export.py        оркестрация: собрать payload’ы, сухой прогон или отправка
    cli.py           запуск из командной строки (по умолчанию --dry-run)
```

Запуск сухого прогона на примере:

```
cd fsm-export
python -m fsm_export.cli --input samples/goplant_report.sample.json --dry-run
```

Боевой режим (когда будут данные аккаунта) — задать `config.json` и `--send`
с токеном из варианта A:

```
python -m fsm_export.cli --input report.json --config config.json --send --token "ВСТАВЛЕННЫЙ_BEARER"
```

---

## 6. Что нужно, чтобы запустить по-настоящему

Чтобы перейти от сухого прогона к реальной отправке в тестовый FSM, мне нужны:

1. **URL кластера** тестового аккаунта (напр. `https://eu.fsm.cloud.sap`).
2. **account** (имя тенанта) и **company** тестового аккаунта.
3. **Токен** для варианта A: `Authorization: bearer …` из входа в веб-FSM —
   или, для варианта B, логин/пароль пользователя FSM + используемый client_id.
4. Подтвердить **версии DTO** (ServiceCall/Activity/Equipment/Attachment/UdfMeta)
   — я сниму их с `/api/data/v4/`, как только будет доступ.
5. Как насосы `TEST_332…342` заведены в FSM как **Equipment** — по какому полю
   их искать (`externalId`, `code` или serial) и что туда класть.
6. Есть ли уже нужные **UDF** (моточасы) и **problemType/status/type** коды в
   тестовом аккаунте, или их тоже завести.

Без п.1–3 прототип работает только в сухом прогоне (payload’ы без отправки).

---

## Ссылки

- SAP FSM SDK (официальная клиентская библиотека, OAuth + Data API): https://github.com/SAP/fsm-sdk
- SAP Help — FSM Data Model (список DTO и полей): https://help.sap.com/docs/SAP_FIELD_SERVICE_MANAGEMENT/fsm_data_model/data-model-overview.html
- SAP Help — Attachment DTO: https://help.sap.com/docs/SAP_FIELD_SERVICE_MANAGEMENT/fsm_data_model/attachmentdto_v16.html
- SAP Help — POST Service Call with Optional Activities: https://help.sap.com/docs/SAP_FIELD_SERVICE_MANAGEMENT/fsm_service_api/post-service-call-with-optional-activities.html
- Пример вызова токена и Query API FSM: https://www.elephantis.io/en/blog/blog-1/integrating-sap-fsm-with-microsoft-powerbi-step-by-step-guide-3
