# Этап 1: сборка
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY OrderService.csproj ./
RUN dotnet restore OrderService.csproj
COPY Program.cs ./
# Публикация и проверка в одном шаге: если DLL не появилась, сборка остановится здесь с понятной ошибкой
RUN dotnet publish OrderService.csproj -c Release -o /app/publish \
    && test -f /app/publish/OrderService.dll \
    && ls -la /app/publish

# Этап 2: запуск
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish/ ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "OrderService.dll"]
