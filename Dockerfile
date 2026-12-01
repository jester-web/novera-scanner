FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY server/NoxServer/NoxServer.csproj server/NoxServer/
RUN dotnet restore server/NoxServer/NoxServer.csproj

COPY . .
RUN dotnet publish server/NoxServer/NoxServer.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_ENVIRONMENT=Production
ENV ASPNETCORE_FORWARDEDHEADERS_ENABLED=true

# The platform supplies PORT. Keep the image usable locally as well.
ENV PORT=10000

EXPOSE 10000

CMD ["sh", "-c", "exec dotnet NoxServer.dll --urls http://0.0.0.0:${PORT}"]
