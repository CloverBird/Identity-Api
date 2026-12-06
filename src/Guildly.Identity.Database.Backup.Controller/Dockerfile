FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build

WORKDIR /src

COPY src/Guildly.Identity.Database.Backup.Controller/Guildly.Identity.Database.Backup.Controller.csproj ./

RUN dotnet restore Guildly.Identity.Database.Backup.Controller.csproj

COPY src/Guildly.Identity.Database.Backup.Controller/ ./

RUN dotnet publish Guildly.Identity.Database.Backup.Controller.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final

WORKDIR /app

COPY --from=build /app/publish/ ./

USER $APP_UID

ENTRYPOINT ["dotnet", "Guildly.Identity.Database.Backup.Controller.dll"]