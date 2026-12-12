FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Musx.Core/Musx.Core.csproj src/Musx.Core/
COPY src/Musx.Infrastructure/Musx.Infrastructure.csproj src/Musx.Infrastructure/
COPY src/Musx.Api/Musx.Api.csproj src/Musx.Api/
RUN dotnet restore src/Musx.Api/Musx.Api.csproj
COPY src/ src/
RUN dotnet publish src/Musx.Api/Musx.Api.csproj -c Release --no-restore -o /app

FROM node:24-bookworm-slim AS node

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ARG YT_DLP_VERSION=2026.12.6
COPY --from=node /usr/local/bin/node /usr/local/bin/
RUN apt-get update && apt-get install -y --no-install-recommends python3-venv \
    && python3 -m venv /opt/yt-dlp \
    && /opt/yt-dlp/bin/pip install --no-cache-dir "yt-dlp[default]==${YT_DLP_VERSION}" \
    && rm -rf /var/lib/apt/lists/*
ENV PATH="/opt/yt-dlp/bin:${PATH}"

FROM runtime
WORKDIR /app
COPY --from=build /app/ ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Musx.Api.dll"]
