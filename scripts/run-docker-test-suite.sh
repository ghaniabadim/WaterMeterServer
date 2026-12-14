#!/bin/sh
set -eu

if [ "${RUN_METER_LOAD_TESTS:-false}" = "true" ]; then
    dotnet test WaterMeterServer.EndToEnd.Tests/WaterMeterServer.EndToEnd.Tests.csproj \
        --no-restore -m:1 -nodeReuse:false --filter "Category=Load" \
        --logger "console;verbosity=detailed"
    exit 0
fi

dotnet test WaterMeterServer.Application.Tests/WaterMeterServer.Application.Tests.csproj --no-restore -m:1 -nodeReuse:false
dotnet test WaterMeterServer.Configuration.Tests/WaterMeterServer.Configuration.Tests.csproj --no-restore -m:1 -nodeReuse:false
dotnet test WaterMeterServer.Domain.Tests/WaterMeterServer.Domain.Tests.csproj --no-restore -m:1 -nodeReuse:false
dotnet test WaterMeterServer.Protocol.Tests/WaterMeterServer.Protocol.Tests.csproj --no-restore -m:1 -nodeReuse:false
dotnet test WaterMeterServer.Infrastructure.Tests/WaterMeterServer.Infrastructure.Tests.csproj --no-restore -m:1 -nodeReuse:false
dotnet test WaterMeterServer.WebApi.Tests/WaterMeterServer.WebApi.Tests.csproj --no-restore -m:1 -nodeReuse:false
dotnet test WaterMeterServer.EndToEnd.Tests/WaterMeterServer.EndToEnd.Tests.csproj --no-restore -m:1 -nodeReuse:false
