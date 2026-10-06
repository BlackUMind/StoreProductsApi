var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient();

var app = builder.Build();

app.MapGet("/api/products", async (HttpClient client) =>
{
    var json = await client.GetStringAsync("https://dummyjson.com/products/category/groceries?limit=3&select=title,price,category");
    return Results.Content(json, "application/json");
});

app.Run();
