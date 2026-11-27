// Order Service: оформление заказов.
// При создании заказа синхронно (HTTP/REST) обращается к двум другим сервисам:
//   1) catalog-service   — получить название и актуальную цену товара;
//   2) inventory-service — зарезервировать нужное количество на складе.
// Владеет схемой orders в PostgreSQL.
using System.Net;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Host=localhost;Port=5432;Database=store;Username=store;Password=store";
builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));

var catalogUrl = builder.Configuration["Services:CatalogUrl"] ?? "http://localhost:8081";
var inventoryUrl = builder.Configuration["Services:InventoryUrl"] ?? "http://localhost:8082";
builder.Services.AddHttpClient("catalog", c =>
{
    c.BaseAddress = new Uri(catalogUrl);
    c.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddHttpClient("inventory", c =>
{
    c.BaseAddress = new Uri(inventoryUrl);
    c.Timeout = TimeSpan.FromSeconds(5);
});

var app = builder.Build();

const string SelectOrders =
    "SELECT id, product_id, product_title, quantity, unit_price, total, status, created_at FROM orders.orders";

await InitDatabaseAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), app.Logger);

app.MapGet("/health", () => Results.Ok(new { service = "order-service", status = "ok" }));

// Все заказы
app.MapGet("/api/orders", async (NpgsqlDataSource db) =>
{
    var orders = new List<Order>();
    await using var cmd = db.CreateCommand($"{SelectOrders} ORDER BY id");
    await using var reader = await cmd.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        orders.Add(ReadOrder(reader));
    }
    return Results.Ok(orders);
});

// Заказ по id
app.MapGet("/api/orders/{id:int}", async (int id, NpgsqlDataSource db) =>
{
    await using var cmd = db.CreateCommand($"{SelectOrders} WHERE id = $1");
    cmd.Parameters.AddWithValue(id);
    await using var reader = await cmd.ExecuteReaderAsync();
    return await reader.ReadAsync()
        ? Results.Ok(ReadOrder(reader))
        : Results.NotFound(new { error = $"Заказ {id} не найден" });
});

// Оформить заказ
app.MapPost("/api/orders", async (OrderInput input, IHttpClientFactory http, NpgsqlDataSource db, ILogger<Program> logger) =>
{
    if (input.ProductId is null || input.Quantity is null or <= 0)
    {
        return Results.BadRequest(new { error = "Нужны поля productId и quantity (> 0)" });
    }
    var productId = input.ProductId.Value;
    var quantity = input.Quantity.Value;

    // 1. Товар и цена — из catalog-service
    var catalog = http.CreateClient("catalog");
    ProductDto? product;
    try
    {
        logger.LogInformation("-> catalog-service: GET /api/products/{ProductId}", productId);
        var resp = await catalog.GetAsync($"/api/products/{productId}");
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return Results.NotFound(new { error = $"Товар {productId} не найден в каталоге" });
        }
        resp.EnsureSuccessStatusCode();
        product = await resp.Content.ReadFromJsonAsync<ProductDto>();
    }
    catch (Exception ex)
    {
        logger.LogError("catalog-service недоступен: {Message}", ex.Message);
        return Results.Problem("catalog-service недоступен", statusCode: 503);
    }
    if (product is null)
    {
        return Results.Problem("Пустой ответ catalog-service", statusCode: 502);
    }

    // 2. Резерв — в inventory-service
    var inventory = http.CreateClient("inventory");
    try
    {
        logger.LogInformation("-> inventory-service: POST /api/stock/{ProductId}/reserve (quantity={Qty})", productId, quantity);
        var resp = await inventory.PostAsJsonAsync($"/api/stock/{productId}/reserve", new { quantity });
        if (resp.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
        {
            var details = await resp.Content.ReadFromJsonAsync<Dictionary<string, object>>();
            return Results.Conflict(new { error = "Заказ отклонён складом", inventory = details });
        }
        resp.EnsureSuccessStatusCode();
    }
    catch (Exception ex)
    {
        logger.LogError("inventory-service недоступен: {Message}", ex.Message);
        return Results.Problem("inventory-service недоступен", statusCode: 503);
    }

    // 3. Сохраняем заказ; если не получилось — возвращаем резерв на склад
    try
    {
        await using var cmd = db.CreateCommand(
            """
            INSERT INTO orders.orders (product_id, product_title, quantity, unit_price, total, status)
            VALUES ($1, $2, $3, $4, $5, 'CREATED')
            RETURNING id, product_id, product_title, quantity, unit_price, total, status, created_at
            """);
        cmd.Parameters.AddWithValue(productId);
        cmd.Parameters.AddWithValue(product.Title);
        cmd.Parameters.AddWithValue(quantity);
        cmd.Parameters.AddWithValue(product.Price);
        cmd.Parameters.AddWithValue(product.Price * quantity);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        var order = ReadOrder(reader);
        logger.LogInformation("Заказ {OrderId} создан: {Qty} x {Title} = {Total}", order.Id, quantity, product.Title, order.Total);
        return Results.Created($"/api/orders/{order.Id}", order);
    }
    catch (Exception ex)
    {
        logger.LogError("Не удалось сохранить заказ: {Message}. Отменяем резерв.", ex.Message);
        await inventory.PostAsJsonAsync($"/api/stock/{productId}/release", new { quantity });
        return Results.Problem("Не удалось сохранить заказ", statusCode: 500);
    }
});

app.Run();

static Order ReadOrder(NpgsqlDataReader r) => new(
    r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetInt32(3),
    r.GetDecimal(4), r.GetDecimal(5), r.GetString(6), r.GetDateTime(7));

static async Task InitDatabaseAsync(NpgsqlDataSource db, ILogger logger)
{
    const string sql =
        """
        CREATE SCHEMA IF NOT EXISTS orders;
        CREATE TABLE IF NOT EXISTS orders.orders (
            id            SERIAL PRIMARY KEY,
            product_id    INT NOT NULL,
            product_title TEXT NOT NULL,
            quantity      INT NOT NULL CHECK (quantity > 0),
            unit_price    NUMERIC(10, 2) NOT NULL,
            total         NUMERIC(12, 2) NOT NULL,
            status        TEXT NOT NULL,
            created_at    TIMESTAMPTZ NOT NULL DEFAULT now()
        );
        """;

    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await using var cmd = db.CreateCommand(sql);
            await cmd.ExecuteNonQueryAsync();
            logger.LogInformation("Схема orders готова");
            return;
        }
        catch (Exception ex) when (attempt < 15)
        {
            logger.LogWarning("PostgreSQL пока недоступен (попытка {Attempt}): {Message}", attempt, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

record OrderInput(int? ProductId, int? Quantity);
record ProductDto(int Id, string Title, decimal Price, string Category);
record Order(int Id, int ProductId, string ProductTitle, int Quantity, decimal UnitPrice, decimal Total, string Status, DateTime CreatedAt);
