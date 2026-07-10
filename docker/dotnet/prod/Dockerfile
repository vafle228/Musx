# Этап сборки
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build

WORKDIR "/src"
COPY ["../../../server", "./server"]
COPY ["../../../Musx.Release.sln", "./"]

# Восстанавливаем зависимости
RUN dotnet restore "./Musx.Release.sln"

# Публикуем только API проект (не все решение)
WORKDIR "/src/server/Musx.Api"
RUN dotnet publish -c Release -o /app/publish --no-restore

# Этап запуска
FROM mcr.microsoft.com/dotnet/aspnet:8.0

ENV ASPNETCORE_ENVIROMENT=Realease
ENV ASPNETCORE_URLS=http://0.0.0.0:8000

WORKDIR "/app"
COPY --from=build /app/publish .