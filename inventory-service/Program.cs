// Inventory Service: остатки товаров на складе и их резервирование.
// Владеет схемой inventory в PostgreSQL.
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Host=localhost;Port=5432;Database=store;Username=store;Password=store";
builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));

var app = builder.Build();

await InitDatabaseAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), app.Logger);

app.MapGet("/health", () => Results.Ok(new { service = "inventory-service", status = "ok" }));

// Все остатки
app.MapGet("/api/stock", async (NpgsqlDataSource db) =>
{
    var items = new List<StockItem>();
    await using var cmd = db.CreateCommand(
        "SELECT product_id, quantity, updated_at FROM inventory.stock ORDER BY product_id");
    await using var reader = await cmd.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        items.Add(ReadStock(reader));
    }
    return Results.Ok(items);
});

// Остаток одного товара
app.MapGet("/api/stock/{productId:int}", async (int productId, NpgsqlDataSource db) =>
{
    await using var cmd = db.CreateCommand(
        "SELECT product_id, quantity, updated_at FROM inventory.stock WHERE product_id = $1");
    cmd.Parameters.AddWithValue(productId);
    await using var reader = await cmd.ExecuteReaderAsync();
    return await reader.ReadAsync()
        ? Results.Ok(ReadStock(reader))
        : Results.NotFound(new { error = $"Нет данных об остатке товара {productId}" });
});

// Установить остаток (приход на склад / инвентаризация)
app.MapPut("/api/stock/{productId:int}", async (int productId, QuantityInput input, NpgsqlDataSource db) =>
{
    if (input.Quantity is null or < 0)
    {
        return Results.BadRequest(new { error = "quantity должен быть >= 0" });
    }

    await using var cmd = db.CreateCommand(
        """
        INSERT INTO inventory.stock (product_id, quantity) VALUES ($1, $2)
        ON CONFLICT (product_id) DO UPDATE SET quantity = EXCLUDED.quantity, updated_at = now()
        RETURNING product_id, quantity, updated_at
        """);
    cmd.Parameters.AddWithValue(productId);
    cmd.Parameters.AddWithValue(input.Quantity.Value);
    await using var reader = await cmd.ExecuteReaderAsync();
    await reader.ReadAsync();
    return Results.Ok(ReadStock(reader));
});

// Зарезервировать товар под заказ (вызывает order-service).
// Списание атомарное: остаток не может уйти в минус даже при параллельных заказах.
app.MapPost("/api/stock/{productId:int}/reserve", async (int productId, QuantityInput input, NpgsqlDataSource db, ILogger<Program> logger) =>
{
    if (input.Quantity is null or <= 0)
    {
        return Results.BadRequest(new { error = "quantity должен быть > 0" });
    }

    await using var cmd = db.CreateCommand(
        """
        UPDATE inventory.stock SET quantity = quantity - $2, updated_at = now()
        WHERE product_id = $1 AND quantity >= $2
        RETURNING product_id, quantity, updated_at
        """);
    cmd.Parameters.AddWithValue(productId);
    cmd.Parameters.AddWithValue(input.Quantity.Value);
    await using (var reader = await cmd.ExecuteReaderAsync())
    {
        if (await reader.ReadAsync())
        {
            var item = ReadStock(reader);
            logger.LogInformation("Зарезервировано {Qty} шт. товара {ProductId}, осталось {Left}",
                input.Quantity, productId, item.Quantity);
            return Results.Ok(item);
        }
    }

    // Резерв не удался: либо товара нет на складе, либо его не хватает
    await using var check = db.CreateCommand("SELECT quantity FROM inventory.stock WHERE product_id = $1");
    check.Parameters.AddWithValue(productId);
    var available = await check.ExecuteScalarAsync();
    return available is null
        ? Results.NotFound(new { error = $"Нет данных об остатке товара {productId}" })
        : Results.Conflict(new { error = "Недостаточно товара на складе", available, requested = input.Quantity });
});

// Вернуть резерв (компенсация, если заказ не удалось сохранить)
app.MapPost("/api/stock/{productId:int}/release", async (int productId, QuantityInput input, NpgsqlDataSource db) =>
{
    if (input.Quantity is null or <= 0)
    {
        return Results.BadRequest(new { error = "quantity должен быть > 0" });
    }

    await using var cmd = db.CreateCommand(
        """
        UPDATE inventory.stock SET quantity = quantity + $2, updated_at = now()
        WHERE product_id = $1
        RETURNING product_id, quantity, updated_at
        """);
    cmd.Parameters.AddWithValue(productId);
    cmd.Parameters.AddWithValue(input.Quantity.Value);
    await using var reader = await cmd.ExecuteReaderAsync();
    return await reader.ReadAsync()
        ? Results.Ok(ReadStock(reader))
        : Results.NotFound(new { error = $"Нет данных об остатке товара {productId}" });
});

app.Run();

static StockItem ReadStock(NpgsqlDataReader r) =>
    new(r.GetInt32(0), r.GetInt32(1), r.GetDateTime(2));

static async Task InitDatabaseAsync(NpgsqlDataSource db, ILogger logger)
{
    // Начальные остатки для трёх стартовых товаров каталога (id 1..3)
    const string sql =
        """
        CREATE SCHEMA IF NOT EXISTS inventory;
        CREATE TABLE IF NOT EXISTS inventory.stock (
            product_id INT PRIMARY KEY,
            quantity   INT NOT NULL CHECK (quantity >= 0),
            updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
        );
        INSERT INTO inventory.stock (product_id, quantity)
        SELECT * FROM (VALUES (1, 100), (2, 20), (3, 50)) AS seed(product_id, quantity)
        WHERE NOT EXISTS (SELECT 1 FROM inventory.stock);
        """;

    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await using var cmd = db.CreateCommand(sql);
            await cmd.ExecuteNonQueryAsync();
            logger.LogInformation("Схема inventory готова");
            return;
        }
        catch (Exception ex) when (attempt < 15)
        {
            logger.LogWarning("PostgreSQL пока недоступен (попытка {Attempt}): {Message}", attempt, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

record StockItem(int ProductId, int Quantity, DateTime UpdatedAt);
record QuantityInput(int? Quantity);
