# Примеры запросов curl

Команды выполняются из корня репозитория. В Windows PowerShell пишите `curl.exe` (а не `curl`,
который в PowerShell 5 является псевдонимом `Invoke-WebRequest`); в Linux/macOS — просто `curl`. Тела запросов лежат в
JSON-файлах этой папки и передаются через `--data "@файл"`, поэтому кавычки экранировать не нужно.

| Сервис | Адрес на хосте |
|---|---|
| catalog-service | http://localhost:8081 |
| inventory-service | http://localhost:8082 |
| order-service | http://localhost:8083 |

## Проверка, что сервисы живы

```bash
curl.exe -i http://localhost:8081/health
curl.exe -i http://localhost:8082/health
curl.exe -i http://localhost:8083/health
```

## Catalog Service

```bash
# все товары
curl.exe -i http://localhost:8081/api/products

# один товар
curl.exe -i http://localhost:8081/api/products/1

# добавить товар
curl.exe -i -X POST http://localhost:8081/api/products -H "Content-Type: application/json" --data "@api-tests/product.json"

# (необязательно, нужен интернет) импортировать товары из DummyJSON
curl.exe -i -X POST http://localhost:8081/api/products/import
```

## Inventory Service

```bash
# все остатки
curl.exe -i http://localhost:8082/api/stock

# остаток товара 1
curl.exe -i http://localhost:8082/api/stock/1

# установить остаток товара 4 (Green Tea) = 40
curl.exe -i -X PUT http://localhost:8082/api/stock/4 -H "Content-Type: application/json" --data "@api-tests/stock.json"
```

## Order Service (взаимодействие сервисов)

```bash
# оформить заказ: 3 шт. товара 1
# order-service сам сходит в catalog-service за ценой и в inventory-service за резервом
curl.exe -i -X POST http://localhost:8083/api/orders -H "Content-Type: application/json" --data "@api-tests/order.json"

# остаток товара 1 уменьшился на 3
curl.exe -i http://localhost:8082/api/stock/1

# список заказов
curl.exe -i http://localhost:8083/api/orders

# заказ больше остатка -> 409 Conflict (ответ склада)
curl.exe -i -X POST http://localhost:8083/api/orders -H "Content-Type: application/json" --data "@api-tests/order-too-many.json"

# несуществующий товар -> 404 Not Found (ответ каталога)
curl.exe -i -X POST http://localhost:8083/api/orders -H "Content-Type: application/json" --data "@api-tests/order-unknown-product.json"
```

## Данные в PostgreSQL

```bash
docker compose exec postgres psql -U store -d store -c "SELECT * FROM catalog.products;"
docker compose exec postgres psql -U store -d store -c "SELECT * FROM inventory.stock;"
docker compose exec postgres psql -U store -d store -c "SELECT * FROM orders.orders;"
```

## Проверка сохранения данных после перезапуска

```bash
docker compose down        # контейнеры удаляются, volume db_data остаётся
docker compose up -d
curl.exe -i http://localhost:8083/api/orders   # созданные ранее заказы на месте
```

`docker compose down -v` удаляет и volume — после него база будет создана заново.
