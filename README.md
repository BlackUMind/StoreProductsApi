# Store — микросервисная система магазина

Учебный проект: каталог товаров, складские остатки и заказы. Три сервиса на .NET 10 (Minimal API),
общая база PostgreSQL 16, запуск одной командой через Docker Compose.

> Первая версия проекта была одним сервисом `StoreProductsApi`, который получал товары из DummyJSON.
> Теперь это часть `catalog-service` (необязательный импорт `POST /api/products/import`).

## Идея системы

Сотрудник магазина ведёт каталог товаров, принимает поставки на склад и оформляет заказы покупателей.
При оформлении заказа система сама берёт актуальную цену из каталога и резервирует товар на складе;
если товара не хватает, заказ отклоняется. Все данные хранятся в PostgreSQL и не теряются после
перезапуска контейнеров.

### Минимальный пользовательский сценарий

1. Посмотреть каталог товаров — `GET :8081/api/products`.
2. Посмотреть остатки на складе — `GET :8082/api/stock`.
3. Оформить заказ: 3 шт. товара 1 — `POST :8083/api/orders`.
   Order Service запрашивает товар и цену у Catalog Service, резервирует 3 шт. в Inventory Service
   и сохраняет заказ с суммой.
4. Убедиться, что остаток товара 1 уменьшился со 100 до 97 — `GET :8082/api/stock/1`.
5. Попробовать заказать больше, чем есть, — получить `409 Conflict`.
6. Перезапустить систему (`docker compose down` → `docker compose up -d`) — заказ и остатки на месте.

## Сервисы

| Сервис | Папка | Порт на хосте | Ответственность | Данные в PostgreSQL |
|---|---|---|---|---|
| catalog-service | [`catalog-service/`](catalog-service) | 8081 | Справочник товаров: название, цена, категория | схема `catalog`, таблица `products` |
| inventory-service | [`inventory-service/`](inventory-service) | 8082 | Остатки на складе, атомарный резерв и возврат | схема `inventory`, таблица `stock` |
| order-service | [`order-service/`](order-service) | 8083 | Оформление заказов, вызывает два других сервиса | схема `orders`, таблица `orders` |
| web | [`web/`](web) | **3000** | Сайт магазина (nginx): витрина, корзина, заказы, склад; проксирует `/api/*` к сервисам | — |
| postgres | образ `postgres:16` | 5433 | База данных `store`, volume `db_data` | — |

Каждый сервис владеет только своей схемой и создаёт её при старте; чужие данные он получает только
через REST API соседнего сервиса. При первом запуске в каталог добавляются 3 товара
(Apple, Beef Steak, Cat Food), на склад — остатки 100, 20 и 50 шт.

### API

**catalog-service** (`http://localhost:8081`)

| Метод | Путь | Описание |
|---|---|---|
| GET | `/health` | проверка работоспособности |
| GET | `/api/products` | все товары |
| GET | `/api/products/{id}` | товар по id |
| POST | `/api/products` | добавить товар `{ "title", "price", "category" }` |
| POST | `/api/products/import` | импорт товаров из DummyJSON (нужен интернет, необязательно) |

**inventory-service** (`http://localhost:8082`)

| Метод | Путь | Описание |
|---|---|---|
| GET | `/health` | проверка работоспособности |
| GET | `/api/stock` | все остатки |
| GET | `/api/stock/{productId}` | остаток товара |
| PUT | `/api/stock/{productId}` | установить остаток `{ "quantity" }` |
| POST | `/api/stock/{productId}/reserve` | зарезервировать `{ "quantity" }`; `409`, если не хватает |
| POST | `/api/stock/{productId}/release` | вернуть резерв `{ "quantity" }` |

**order-service** (`http://localhost:8083`)

| Метод | Путь | Описание |
|---|---|---|
| GET | `/health` | проверка работоспособности |
| GET | `/api/orders` | все заказы |
| GET | `/api/orders/{id}` | заказ по id |
| POST | `/api/orders` | оформить заказ `{ "productId", "quantity" }` |

### Взаимодействие сервисов

```
клиент ── POST /api/orders ──► order-service
                                  │ 1. GET  /api/products/{id}          ──► catalog-service   (название, цена)
                                  │ 2. POST /api/stock/{id}/reserve     ──► inventory-service (резерв)
                                  │ 3. INSERT INTO orders.orders        ──► PostgreSQL
                                  └─ если шаг 3 не удался: POST /api/stock/{id}/release (возврат резерва)
```

Внутри сети Docker Compose сервисы обращаются друг к другу по именам: `http://catalog-service:8080`,
`http://inventory-service:8080`, `postgres:5432`. Адреса передаются через переменные окружения
в `docker-compose.yml`.

## Сайт магазина

После запуска откройте **http://localhost:3000**.

| Раздел | Что можно сделать |
|---|---|
| Каталог | посмотреть товары, цены и остатки; выбрать количество и положить в корзину; оформить заказ |
| Заказы | список всех заказов с суммой и датой |
| Склад | для сотрудников: добавить товар, оформить поставку (задать остаток), импортировать товары из DummyJSON |

Внизу страницы — индикаторы: работают ли сервисы каталога, склада и заказов.

Сайт — это один файл `web/site/index.html` (HTML + CSS + JavaScript без фреймворков) в контейнере nginx.
nginx отдаёт страницу и пересылает запросы дальше: `/api/products` → catalog-service, `/api/stock` → inventory-service,
`/api/orders` → order-service. Поэтому браузеру достаточно одного адреса, а настройка CORS не нужна.

## Архитектура (C4)

- Редактируемая схема: [`docs/architecture.drawio`](docs/architecture.drawio) — четыре страницы (Context, Container, Component, Code), открывается в diagrams.net.
- Экспорт: [`docs/architecture.png`](docs/architecture.png) и [`docs/architecture.pdf`](docs/architecture.pdf).

**Уровень 1 — System Context**

![C4 Context](docs/c4-1-context.png)

**Уровень 2 — Containers**

![C4 Container](docs/c4-2-container.png)

**Уровень 3 — Components (order-service)**

![C4 Component](docs/c4-3-component.png)

**Уровень 4 — Code (order-service)**

UML-диаграмма классов: основные типы из `order-service/Program.cs` и связи между ними.
Пунктирная стрелка — зависимость (один класс создаёт, принимает, разбирает или использует другой).
Серые классы с пунктирной рамкой находятся в других сервисах: с ними order-service связан только через HTTP/JSON.

![C4 Code](docs/c4-4-code.png)

| Класс | Что это |
|---|---|
| `Program` | Minimal API: HTTP-методы `GET/POST /api/orders`, `/health`, чтение строки заказа, создание схемы БД |
| `OrderInput` | тело запроса на заказ: `productId`, `quantity` |
| `ProductDto` | ответ catalog-service (повторяет его `Product`) |
| `Order` | заказ: ответ API и строка таблицы `orders.orders` |
| `IHttpClientFactory` / `HttpClient` | именованные клиенты `catalog` и `inventory` для вызова соседних сервисов |
| `NpgsqlDataSource` / `NpgsqlCommand` | подключение к PostgreSQL и выполнение SQL |

## Запуск

Нужны Docker Desktop (или Docker Engine) с Docker Compose v2 и свободные порты 3000, 8081–8083 и 5433.
Порт 8080 на хосте не используется.

```bash
git clone https://github.com/BlackUMind/StoreProductsApi.git
cd StoreProductsApi
docker compose up --build
```

Или в фоне:

```bash
docker compose up -d --build
docker compose ps
```

Первая сборка скачивает образы .NET SDK и PostgreSQL, это занимает несколько минут.
Сервисы ждут готовности PostgreSQL (healthcheck), затем создают свои таблицы.

Остановка:

```bash
docker compose down       # данные остаются в volume db_data
docker compose down -v    # удалить и данные
```

## Проверка

### Автоматически (сценарий + доказательства для защиты)

Windows PowerShell, из корня репозитория:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\demo.ps1
```

Linux / macOS / Git Bash:

```bash
bash scripts/demo.sh
```

Скрипт запускает систему с нуля (`docker compose down -v` → `up -d --build`), проходит весь сценарий,
перезапускает контейнеры и сохраняет вывод всех команд в папку [`evidence/`](evidence):

| Файл | Что показывает |
|---|---|
| `01-compose-up.txt` | сборка и запуск `docker compose up` |
| `02-compose-ps.txt` | все контейнеры в `docker compose ps`, volume `db_data` |
| `03-api-scenario.txt` | запросы к API и ответы, включая `409` и `404` |
| `04-service-logs.txt` | логи: order-service вызывает catalog-service и inventory-service |
| `05-db-data.txt` | содержимое таблиц PostgreSQL |
| `06-restart-persistence.txt` | `down` → `up`: заказы и остатки сохранились |

Флаг `-KeepData` (PowerShell) или `--keep-data` (bash) запускает сценарий без удаления данных.

### Вручную

- curl: [`api-tests/curl-examples.md`](api-tests/curl-examples.md) (тела запросов — JSON-файлы в `api-tests/`).
- Postman: импортировать [`api-tests/StoreMicroservices.postman_collection.json`](api-tests/StoreMicroservices.postman_collection.json)
  и запустить папки по порядку через Collection Runner — в коллекции есть проверки кодов ответа.

Пример (PowerShell — `curl.exe`, Linux/macOS — `curl`):

```bash
curl.exe -i -X POST http://localhost:8083/api/orders -H "Content-Type: application/json" --data "@api-tests/order.json"
```

Ответ `201 Created`:

```json
{"id":1,"productId":1,"productTitle":"Apple","quantity":3,"unitPrice":1.99,"total":5.97,"status":"CREATED","createdAt":"..."}
```

## Структура репозитория

```
├── catalog-service/      Program.cs, CatalogService.csproj, Dockerfile
├── inventory-service/    Program.cs, InventoryService.csproj, Dockerfile
├── order-service/        Program.cs, OrderService.csproj, Dockerfile
├── web/                  сайт магазина: site/index.html, nginx.conf, Dockerfile
├── docker-compose.yml    5 контейнеров + volume db_data
├── docs/                 C4: architecture.drawio, architecture.png, architecture.pdf
├── api-tests/            curl-примеры, JSON-тела, Postman-коллекция
├── scripts/              demo.ps1, demo.sh — сценарий и сбор доказательств
└── evidence/             вывод команд для защиты
```

## Технологии

.NET 10 (ASP.NET Core Minimal API), Npgsql, nginx, HTML/CSS/JavaScript, PostgreSQL 16, Docker, Docker Compose, draw.io (C4), curl / Postman.
