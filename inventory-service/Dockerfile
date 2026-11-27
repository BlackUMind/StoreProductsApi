# Этап 1: сборка
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY InventoryService.csproj ./
RUN dotnet restore InventoryService.csproj
COPY Program.cs ./
# Публикация и проверка в одном шаге: если DLL не появилась, сборка остановится здесь с понятной ошибкой
RUN dotnet publish InventoryService.csproj -c Release -o /app/publish \
    && test -f /app/publish/InventoryService.dll \
    && ls -la /app/publish

# Этап 2: запуск
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish/ ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "InventoryService.dll"]
