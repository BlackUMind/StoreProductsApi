// Catalog Service: справочник товаров магазина (название, цена, категория).
// Владеет схемой catalog в PostgreSQL.
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Host=localhost;Port=5432;Database=store;Username=store;Password=store";
builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
builder.Services.AddHttpClient();

var app = builder.Build();

await InitDatabaseAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), app.Logger);

app.MapGet("/health", () => Results.Ok(new { service = "catalog-service", status = "ok" }));

// Список всех товаров
app.MapGet("/api/products", async (NpgsqlDataSource db) =>
{
    var products = new List<Product>();
    await using var cmd = db.CreateCommand(
        "SELECT id, title, price, category FROM catalog.products ORDER BY id");
    await using var reader = await cmd.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        products.Add(ReadProduct(reader));
    }
    return Results.Ok(products);
});

// Один товар по id (этот метод вызывает order-service)
app.MapGet("/api/products/{id:int}", async (int id, NpgsqlDataSource db) =>
{
    await using var cmd = db.CreateCommand(
        "SELECT id, title, price, category FROM catalog.products WHERE id = $1");
    cmd.Parameters.AddWithValue(id);
    await using var reader = await cmd.ExecuteReaderAsync();
    return await reader.ReadAsync()
        ? Results.Ok(ReadProduct(reader))
        : Results.NotFound(new { error = $"Товар {id} не найден" });
});

// Добавить товар
app.MapPost("/api/products", async (ProductInput input, NpgsqlDataSource db) =>
{
    if (string.IsNullOrWhiteSpace(input.Title) || input.Price is null or < 0)
    {
        return Results.BadRequest(new { error = "Нужны поля title и price (price >= 0)" });
    }

    await using var cmd = db.CreateCommand(
        """
        INSERT INTO catalog.products (title, price, category)
        VALUES ($1, $2, $3)
        ON CONFLICT (title) DO NOTHING
        RETURNING id, title, price, category
        """);
    cmd.Parameters.AddWithValue(input.Title.Trim());
    cmd.Parameters.AddWithValue(input.Price.Value);
    cmd.Parameters.AddWithValue(string.IsNullOrWhiteSpace(input.Category) ? "other" : input.Category.Trim());
    await using var reader = await cmd.ExecuteReaderAsync();
    if (!await reader.ReadAsync())
    {
        return Results.Conflict(new { error = $"Товар '{input.Title}' уже есть в каталоге" });
    }
    var product = ReadProduct(reader);
    return Results.Created($"/api/products/{product.Id}", product);
});

// Импорт товаров из внешнего API DummyJSON (нужен интернет; необязательная функция,
// сохранена из первой версии проекта)
app.MapPost("/api/products/import", async (IHttpClientFactory httpFactory, NpgsqlDataSource db) =>
{
    var client = httpFactory.CreateClient();
    DummyJsonResponse? data;
    try
    {
        data = await client.GetFromJsonAsync<DummyJsonResponse>(
            "https://dummyjson.com/products/category/groceries?limit=10&select=title,price,category");
    }
    catch (Exception ex)
    {
        return Results.Problem($"Внешний API недоступен: {ex.Message}", statusCode: 502);
    }

    var imported = 0;
    foreach (var p in data?.Products ?? [])
    {
        await using var cmd = db.CreateCommand(
            "INSERT INTO catalog.products (title, price, category) VALUES ($1, $2, $3) ON CONFLICT (title) DO NOTHING");
        cmd.Parameters.AddWithValue(p.Title);
        cmd.Parameters.AddWithValue(p.Price);
        cmd.Parameters.AddWithValue(p.Category);
        imported += await cmd.ExecuteNonQueryAsync();
    }
    return Results.Ok(new { imported });
});

app.Run();

static Product ReadProduct(NpgsqlDataReader r) =>
    new(r.GetInt32(0), r.GetString(1), r.GetDecimal(2), r.GetString(3));

static async Task InitDatabaseAsync(NpgsqlDataSource db, ILogger logger)
{
    const string sql =
        """
        CREATE SCHEMA IF NOT EXISTS catalog;
        CREATE TABLE IF NOT EXISTS catalog.products (
            id         SERIAL PRIMARY KEY,
            title      TEXT NOT NULL UNIQUE,
            price      NUMERIC(10, 2) NOT NULL CHECK (price >= 0),
            category   TEXT NOT NULL,
            created_at TIMESTAMPTZ NOT NULL DEFAULT now()
        );
        INSERT INTO catalog.products (title, price, category)
        SELECT * FROM (VALUES
            ('Apple', 1.99, 'groceries'),
            ('Beef Steak', 12.99, 'groceries'),
            ('Cat Food', 8.99, 'groceries')
        ) AS seed(title, price, category)
        WHERE NOT EXISTS (SELECT 1 FROM catalog.products);
        """;

    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await using var cmd = db.CreateCommand(sql);
            await cmd.ExecuteNonQueryAsync();
            logger.LogInformation("Схема catalog готова");
            return;
        }
        catch (Exception ex) when (attempt < 15)
        {
            logger.LogWarning("PostgreSQL пока недоступен (попытка {Attempt}): {Message}", attempt, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

record Product(int Id, string Title, decimal Price, string Category);
record ProductInput(string? Title, decimal? Price, string? Category);
record DummyJsonResponse(List<DummyJsonProduct> Products);
record DummyJsonProduct(string Title, decimal Price, string Category);
