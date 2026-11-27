<#
  Демонстрация минимального сценария и сбор доказательств для защиты.
  Запуск из корня репозитория:
      powershell -ExecutionPolicy Bypass -File scripts\demo.ps1
  По умолчанию стартует "с нуля" (docker compose down -v удаляет volume db_data).
  Чтобы сохранить существующие данные, добавьте -KeepData.
  Результаты пишутся в папку evidence\.
#>
param([switch]$KeepData)

$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8
$env:BUILDKIT_PROGRESS = 'plain'
$env:COMPOSE_BAKE = 'false'   # собирать образы по одному, а не тремя параллельно

$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root
$Evidence = Join-Path $Root 'evidence'
New-Item -ItemType Directory -Force -Path $Evidence | Out-Null

function Step([string]$File, [string]$Title, [scriptblock]$Block) {
    $path = Join-Path $Evidence $File
    $text = $Block.ToString().Trim()
    # PowerShell 5 оборачивает stderr программ (docker пишет туда прогресс) в ErrorRecord;
    # достаём исходный текст, а пустые строки не превращаем в "RemoteException"
    $output = & $Block 2>&1 | ForEach-Object {
        if ($_ -is [System.Management.Automation.ErrorRecord]) {
            $m = $_.Exception.Message
            if ($m -eq 'System.Management.Automation.RemoteException') { '' } else { $m }
        } else { "$_" }
    }
    $lines = @("### $Title", "PS> $text", "") + $output + @("", "")
    $lines | Out-File -FilePath $path -Encoding utf8 -Append
    Write-Host "### $Title" -ForegroundColor Cyan
    Write-Host "PS> $text" -ForegroundColor DarkGray
    $output | ForEach-Object { Write-Host $_ }
    Write-Host ""
}

function Reset-File([string]$File) {
    $path = Join-Path $Evidence $File
    "Дата: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')`n" | Out-File -FilePath $path -Encoding utf8
}

function Wait-Healthy {
    foreach ($port in 8081, 8082, 8083) {
        for ($i = 0; $i -lt 60; $i++) {
            try {
                $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 2 "http://localhost:$port/health"
                if ($r.StatusCode -eq 200) { break }
            } catch { Start-Sleep -Seconds 2 }
        }
    }
}

$files = '01-compose-up.txt', '02-compose-ps.txt', '03-api-scenario.txt', '04-service-logs.txt', '05-db-data.txt', '06-restart-persistence.txt'
$files | ForEach-Object { Reset-File $_ }

# 1. Запуск с нуля
if (-not $KeepData) {
    Step '01-compose-up.txt' 'Очистка: контейнеры и volume удалены' { docker compose down -v }
}
Step '01-compose-up.txt' 'Сборка образов' { docker compose build }
Step '01-compose-up.txt' 'Запуск всей системы' { docker compose up -d }
Wait-Healthy

# 2. Все сервисы и PostgreSQL
Step '02-compose-ps.txt' 'Состояние контейнеров' { docker compose ps }
Step '02-compose-ps.txt' 'Volume для данных PostgreSQL' { docker volume ls --filter name=db_data }

# 3. Сценарий через API
$f = '03-api-scenario.txt'
Step $f 'Health catalog-service'   { curl.exe -s -i http://localhost:8081/health }
Step $f 'Health inventory-service' { curl.exe -s -i http://localhost:8082/health }
Step $f 'Health order-service'     { curl.exe -s -i http://localhost:8083/health }
Step $f 'Каталог товаров'          { curl.exe -s -i http://localhost:8081/api/products }
Step $f 'Остатки на складе'        { curl.exe -s -i http://localhost:8082/api/stock }
Step $f 'Добавить товар в каталог' { curl.exe -s -i -X POST http://localhost:8081/api/products -H "Content-Type: application/json" --data "@api-tests/product.json" }
Step $f 'Поставка на склад: товар 4 = 40 шт.' { curl.exe -s -i -X PUT http://localhost:8082/api/stock/4 -H "Content-Type: application/json" --data "@api-tests/stock.json" }
Step $f 'Оформить заказ: 3 шт. товара 1 (order -> catalog + inventory)' { curl.exe -s -i -X POST http://localhost:8083/api/orders -H "Content-Type: application/json" --data "@api-tests/order.json" }
Step $f 'Остаток товара 1 после заказа (было 100)' { curl.exe -s -i http://localhost:8082/api/stock/1 }
Step $f 'Список заказов'           { curl.exe -s -i http://localhost:8083/api/orders }
Step $f 'Заказ больше остатка -> 409' { curl.exe -s -i -X POST http://localhost:8083/api/orders -H "Content-Type: application/json" --data "@api-tests/order-too-many.json" }
Step $f 'Неизвестный товар -> 404' { curl.exe -s -i -X POST http://localhost:8083/api/orders -H "Content-Type: application/json" --data "@api-tests/order-unknown-product.json" }

# 4. Логи — видно, как order-service вызывает другие сервисы
Step '04-service-logs.txt' 'Логи order-service'     { docker compose logs --no-color order-service }
Step '04-service-logs.txt' 'Логи inventory-service' { docker compose logs --no-color inventory-service }

# 5. Данные в PostgreSQL
$q = '05-db-data.txt'
Step $q 'Таблицы' { docker compose exec -T postgres psql -U store -d store -c "\dt (catalog|inventory|orders).*" }
Step $q 'catalog.products' { docker compose exec -T postgres psql -U store -d store -c "SELECT id, title, price, category FROM catalog.products ORDER BY id;" }
Step $q 'inventory.stock'  { docker compose exec -T postgres psql -U store -d store -c "SELECT * FROM inventory.stock ORDER BY product_id;" }
Step $q 'orders.orders'    { docker compose exec -T postgres psql -U store -d store -c "SELECT * FROM orders.orders ORDER BY id;" }

# 6. Перезапуск: данные сохраняются в volume db_data
$r = '06-restart-persistence.txt'
Step $r 'Остановка и удаление контейнеров (volume остаётся)' { docker compose down }
Step $r 'Контейнеров нет' { docker compose ps }
Step $r 'Повторный запуск' { docker compose up -d }
Wait-Healthy
Step $r 'Состояние после перезапуска' { docker compose ps }
Step $r 'Заказы после перезапуска' { curl.exe -s -i http://localhost:8083/api/orders }
Step $r 'Остаток товара 1 после перезапуска' { curl.exe -s -i http://localhost:8082/api/stock/1 }
Step $r 'orders.orders в PostgreSQL' { docker compose exec -T postgres psql -U store -d store -c "SELECT * FROM orders.orders ORDER BY id;" }

Write-Host "Готово. Результаты в папке evidence\" -ForegroundColor Green
