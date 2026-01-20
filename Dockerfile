# Build
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY StonksBot.sln ./
COPY src/StonksBot/StonksBot.csproj src/StonksBot/
RUN dotnet restore StonksBot.sln

COPY src/ src/
RUN dotnet publish StonksBot.sln -c Release -o /out --no-restore

# Runtime
FROM mcr.microsoft.com/dotnet/runtime:8.0 AS runtime
WORKDIR /app

RUN addgroup --system appgroup && adduser --system --ingroup appgroup appuser

COPY --from=build /out ./

RUN mkdir -p /app/data /app/logs \
    && chown -R appuser:appgroup /app

USER appuser

ENV DB_PATH=/app/data/stonksbot.db

ENTRYPOINT ["dotnet", "StonksBot.dll"]
