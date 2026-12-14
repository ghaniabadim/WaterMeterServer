FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY WaterMeterServer.Domain/WaterMeterServer.Domain.csproj WaterMeterServer.Domain/
COPY WaterMeterServer.Configuration/WaterMeterServer.Configuration.csproj WaterMeterServer.Configuration/
COPY WaterMeterServer.Protocol/WaterMeterServer.Protocol.csproj WaterMeterServer.Protocol/
COPY WaterMeterServer.Application/WaterMeterServer.Application.csproj WaterMeterServer.Application/
COPY WaterMeterServer.Infrastructure/WaterMeterServer.Infrastructure.csproj WaterMeterServer.Infrastructure/
COPY WaterMeterServer.Networking/WaterMeterServer.Networking.csproj WaterMeterServer.Networking/
COPY WaterMeterServer.WebApi/WaterMeterServer.WebApi.csproj WaterMeterServer.WebApi/
COPY WaterMeterServer.WorkerService/WorkerService.csproj WaterMeterServer.WorkerService/
RUN dotnet restore WaterMeterServer.WorkerService/WorkerService.csproj --ignore-failed-sources -p:NuGetAudit=false

COPY . .

RUN dotnet publish WaterMeterServer.WorkerService/WorkerService.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

RUN mkdir -p /var/lib/water-meter/firmware
COPY --from=build /app/publish .

EXPOSE 502 5080
ENTRYPOINT ["dotnet", "WorkerService.dll"]
