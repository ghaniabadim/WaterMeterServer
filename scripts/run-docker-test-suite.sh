#!/bin/sh
set -eu

dotnet test WaterMeterServer.Protocol.Tests/WaterMeterServer.Protocol.Tests.csproj --no-restore -m:1 -nodeReuse:false
dotnet test WaterMeterServer.Infrastructure.Tests/WaterMeterServer.Infrastructure.Tests.csproj --no-restore -m:1 -nodeReuse:false
