FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Musx.Core/Musx.Core.csproj src/Musx.Core/
COPY src/Musx.Infrastructure/Musx.Infrastructure.csproj src/Musx.Infrastructure/
COPY src/Musx.Worker/Musx.Worker.csproj src/Musx.Worker/
RUN dotnet restore src/Musx.Worker/Musx.Worker.csproj
COPY src/ src/
RUN dotnet publish src/Musx.Worker/Musx.Worker.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG FFMPEG_PACKAGE=ffmpeg
ARG CHROMAPRINT_PACKAGE=libchromaprint-tools
RUN apt-get update && apt-get install -y --no-install-recommends "$FFMPEG_PACKAGE" "$CHROMAPRINT_PACKAGE" \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app/ ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Musx.Worker.dll"]
