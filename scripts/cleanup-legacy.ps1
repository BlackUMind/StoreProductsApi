# Однократная уборка после перехода с одного сервиса на три.
# Удаляет старый корневой проект StoreProductsApi и переносит старые доказательства в evidence\legacy-single-service\.
# Запуск из корня репозитория:  powershell -ExecutionPolicy Bypass -File scripts\cleanup-legacy.ps1
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root
git rm -q --ignore-unmatch Program.cs StoreProductsApi.csproj Dockerfile .dockerignore
Remove-Item -Recurse -Force -ErrorAction SilentlyContinue bin, obj
New-Item -ItemType Directory -Force -Path evidence\legacy-single-service | Out-Null
foreach ($f in 'docker-api.txt', 'docker-ps.txt', 'docker-status.txt', 'local-api.txt') {
    if (Test-Path "evidence\$f") { git mv "evidence\$f" "evidence\legacy-single-service\$f" }
}
git status --short
