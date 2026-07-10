# Этап сборки
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build

WORKDIR "/src"
COPY ["../../../", "./"]

# Восстанавливаем зависимости
RUN dotnet restore "./Musx.sln" --no-cache

# Подготавливаем контейнер для разработки
RUN dotnet tool install --global dotnet-ef

ENV ASPNETCORE_ENVIRONMENT=Development
ENV PATH="${PATH}:/root/.dotnet/tools"