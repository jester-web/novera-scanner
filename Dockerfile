
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY server/NoxServer/NoxServer.csproj server/NoxServer/
RUN dotnet restore server/NoxServer/NoxServer.csproj

COPY . .
RUN dotnet publish server/NoxServer/NoxServer.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_ENVIRONMENT=Production

EXPOSE 10000

CMD ["sh", "-c", "dotnet NoxServer.dll --urls http://0.0.0.0:${PORT:-10000}"]
