FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Musx.Core/Musx.Core.csproj src/Musx.Core/
COPY src/Musx.Infrastructure/Musx.Infrastructure.csproj src/Musx.Infrastructure/
COPY src/Musx.Api/Musx.Api.csproj src/Musx.Api/
RUN dotnet restore src/Musx.Api/Musx.Api.csproj
COPY src/ src/
RUN dotnet publish src/Musx.Api/Musx.Api.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/ ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Musx.Api.dll"]
