#!/usr/bin/env bash
# Демонстрация минимального сценария (Linux/macOS/Git Bash).
# Запуск из корня репозитория:  bash scripts/demo.sh   (--keep-data — не удалять volume)
# Результаты пишутся в папку evidence/.
set -u
cd "$(dirname "$0")/.."
mkdir -p evidence
CURL=curl; command -v curl.exe >/dev/null 2>&1 && CURL=curl.exe

step() {  # step <file> <title> <command...>
  local file="evidence/$1" title="$2"; shift 2
  { echo "### $title"; echo "\$ $*"; echo; "$@" 2>&1; echo; echo; } | tee -a "$file"
}
wait_healthy() {
  for port in 8081 8082 8083; do
    for _ in $(seq 1 60); do
      $CURL -fs "http://localhost:$port/health" >/dev/null && break
      sleep 2
    done
  done
}
psql_q() { docker compose exec -T postgres psql -U store -d store -c "$1"; }

for f in 01-compose-up 02-compose-ps 03-api-scenario 04-service-logs 05-db-data 06-restart-persistence; do
  echo "Дата: $(date '+%Y-%m-%d %H:%M:%S')" > "evidence/$f.txt"; echo >> "evidence/$f.txt"
done

[ "${1:-}" = "--keep-data" ] || step 01-compose-up.txt "Очистка: контейнеры и volume удалены" docker compose down -v
export COMPOSE_BAKE=false BUILDKIT_PROGRESS=plain
step 01-compose-up.txt "Сборка образов" docker compose build
step 01-compose-up.txt "Запуск всей системы" docker compose up -d
wait_healthy

step 02-compose-ps.txt "Состояние контейнеров" docker compose ps
step 02-compose-ps.txt "Volume для данных PostgreSQL" docker volume ls --filter name=db_data

F=03-api-scenario.txt
J=(-H "Content-Type: application/json")
step $F "Health catalog-service"   $CURL -s -i http://localhost:8081/health
step $F "Health inventory-service" $CURL -s -i http://localhost:8082/health
step $F "Health order-service"     $CURL -s -i http://localhost:8083/health
step $F "Каталог товаров"          $CURL -s -i http://localhost:8081/api/products
step $F "Остатки на складе"        $CURL -s -i http://localhost:8082/api/stock
step $F "Добавить товар в каталог" $CURL -s -i -X POST http://localhost:8081/api/products "${J[@]}" --data @api-tests/product.json
step $F "Поставка на склад: товар 4 = 40 шт." $CURL -s -i -X PUT http://localhost:8082/api/stock/4 "${J[@]}" --data @api-tests/stock.json
step $F "Оформить заказ: 3 шт. товара 1 (order -> catalog + inventory)" $CURL -s -i -X POST http://localhost:8083/api/orders "${J[@]}" --data @api-tests/order.json
step $F "Остаток товара 1 после заказа (было 100)" $CURL -s -i http://localhost:8082/api/stock/1
step $F "Список заказов"           $CURL -s -i http://localhost:8083/api/orders
step $F "Заказ больше остатка -> 409" $CURL -s -i -X POST http://localhost:8083/api/orders "${J[@]}" --data @api-tests/order-too-many.json
step $F "Неизвестный товар -> 404" $CURL -s -i -X POST http://localhost:8083/api/orders "${J[@]}" --data @api-tests/order-unknown-product.json

step 04-service-logs.txt "Логи order-service"     docker compose logs --no-color order-service
step 04-service-logs.txt "Логи inventory-service" docker compose logs --no-color inventory-service

step 05-db-data.txt "Таблицы"          psql_q '\dt (catalog|inventory|orders).*'
step 05-db-data.txt "catalog.products" psql_q "SELECT id, title, price, category FROM catalog.products ORDER BY id;"
step 05-db-data.txt "inventory.stock"  psql_q "SELECT * FROM inventory.stock ORDER BY product_id;"
step 05-db-data.txt "orders.orders"    psql_q "SELECT * FROM orders.orders ORDER BY id;"

R=06-restart-persistence.txt
step $R "Остановка и удаление контейнеров (volume остаётся)" docker compose down
step $R "Контейнеров нет" docker compose ps
step $R "Повторный запуск" docker compose up -d
wait_healthy
step $R "Состояние после перезапуска" docker compose ps
step $R "Заказы после перезапуска" $CURL -s -i http://localhost:8083/api/orders
step $R "Остаток товара 1 после перезапуска" $CURL -s -i http://localhost:8082/api/stock/1
step $R "orders.orders в PostgreSQL" psql_q "SELECT * FROM orders.orders ORDER BY id;"

echo "Готово. Результаты в папке evidence/"
