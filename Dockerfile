FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY server/NoveraServer/NoveraServer.csproj server/NoveraServer/
RUN dotnet restore server/NoveraServer/NoveraServer.csproj

COPY . .
RUN dotnet publish server/NoveraServer/NoveraServer.csproj \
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

CMD ["sh", "-c", "exec dotnet NoveraServer.dll --urls http://0.0.0.0:${PORT}"]
