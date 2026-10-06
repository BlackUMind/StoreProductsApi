# Каталог товаров

Открыть папку `StoreProductsApi` в VS Code. Команды выполнять в терминале этой папки.

## Локально

```bash
dotnet run --project StoreProductsApi.csproj --urls http://localhost:5086
```

В другом терминале:

```bash
curl.exe -i http://localhost:5086/api/products
```

## Docker

```bash
docker build -t store-products-api .
```

```bash
docker run -d --name store-products-api -p 8081:8080 store-products-api
```

```bash
docker ps
```

```bash
curl.exe -i http://localhost:8081/api/products
```

`GET /api/products` получает три товара из `https://dummyjson.com/products/category/groceries` (нужен интернет).

## Проверка

- [Ответ API при локальном запуске](evidence/local-api.txt).
- [Сборка Docker-образа](evidence/docker-status.txt).
- [Работающий контейнер](evidence/docker-ps.txt).
- [Ответ API из контейнера](evidence/docker-api.txt).

Порт `8081` выбран потому, что `8080` на компьютере занят.
