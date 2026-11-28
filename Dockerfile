FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props GateSight.sln ./
COPY src/GateSight.Domain/GateSight.Domain.csproj src/GateSight.Domain/
COPY src/GateSight.Application/GateSight.Application.csproj src/GateSight.Application/
COPY src/GateSight.Inference/GateSight.Inference.csproj src/GateSight.Inference/
COPY src/GateSight.Storage/GateSight.Storage.csproj src/GateSight.Storage/
COPY src/GateSight.Edge.Api/GateSight.Edge.Api.csproj src/GateSight.Edge.Api/

RUN dotnet restore src/GateSight.Edge.Api/GateSight.Edge.Api.csproj

COPY src/ src/
RUN dotnet publish src/GateSight.Edge.Api/GateSight.Edge.Api.csproj \
    -c Release \
    --no-restore \
    -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .
COPY web/ ./web/
COPY models/README.md ./models/README.md

RUN mkdir -p /app/data /app/models && chown -R app:app /app

USER app

ENV ASPNETCORE_URLS=http://+:5250
ENV Storage__DatabasePath=/app/data/gatesight-edge.db

EXPOSE 5250

HEALTHCHECK --interval=15s --timeout=3s --start-period=10s --retries=3 \
    CMD curl -fsS http://localhost:5250/health/live || exit 1

ENTRYPOINT ["dotnet", "GateSight.Edge.Api.dll"]
