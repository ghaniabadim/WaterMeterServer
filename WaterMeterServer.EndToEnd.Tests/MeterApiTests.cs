using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NodaTime;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class MeterApiTests
{
    [Fact]
    public async Task Meter_provisioning_listing_assignment_and_tenant_scope_work()
    {
        string connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        string httpBase = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        string adminApiKey = RequiredEnvironment("TEST_WORKER_ADMIN_API_KEY");
        ValidateTestTargets(connectionString, httpBase);
        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime()).Options;
        string suffix = Guid.NewGuid().ToString("N");
        string tenantCode = $"api-meter-{suffix}";
        string foreignTenantCode = $"api-meter-other-{suffix}";
        string unsupportedModelCode = $"future-profile-{suffix}";
        string limitedModelCode = $"limited-electromagnetic-{suffix}";
        string readerName = "mr-" + suffix[..12];
        const string readerMobilePhone = "09125554444";
        string readerPassword = "Meter-Reader-Password-1!";
        string meterSerial = $"9987{Random.Shared.NextInt64(0, 100_000_000):D8}";
        string foreignSerial = $"9986{Random.Shared.NextInt64(0, 100_000_000):D8}";
        long tenantId = 0, foreignTenantId = 0, unitId = 0, subscriberId = 0, subscriptionId = 0, userId = 0, deviceId = 0;
        string subscriberName = $"Meter API subscriber {suffix}";
        string accountNumber = $"AC{suffix[..12]}";

        await using (var db = new WaterMeterDbContext(options))
        {
            await db.Database.MigrateAsync();
            var tenant = NewTenant(tenantCode, "API meter test tenant");
            var foreignTenant = NewTenant(foreignTenantCode, "API foreign meter tenant");
            db.Tenants.AddRange(tenant, foreignTenant);
            await db.SaveChangesAsync();
            tenantId = tenant.Id;
            foreignTenantId = foreignTenant.Id;
            var unit = new OperatingUnit
            {
                TenantId = tenantId, Name = "Meter test unit", CreatedAt = DateTime.UtcNow,
                BoundaryGeoJson = "{\"type\":\"Polygon\",\"coordinates\":[[[50,35],[52,35],[52,37],[50,37],[50,35]],[[50.2,35.2],[50.4,35.2],[50.4,35.4],[50.2,35.4],[50.2,35.2]]] }"
            };
            db.OperatingUnits.Add(unit);
            db.DeviceModels.Add(new DeviceModel
            {
                Code = unsupportedModelCode,
                Name = "Unimplemented test profile",
                TechnologyCode = "future-test",
                ProtocolProfileCode = unsupportedModelCode,
                IsActive = true,
                IsProtocolSupported = false
            });
            var limitedModel = new DeviceModel
            {
                Code = limitedModelCode,
                Name = "Limited electromagnetic test model",
                TechnologyCode = "electromagnetic",
                ProtocolProfileCode = "iranian-electromagnetic-v0.3",
                IsActive = true,
                IsProtocolSupported = true
            };
            db.DeviceModels.Add(limitedModel);
            await db.SaveChangesAsync();
            db.DeviceModelCapabilities.Add(new DeviceModelCapability
            {
                DeviceModelId = limitedModel.Id,
                Code = DeviceModelCapabilityCodes.ForCommand("read", 0x70F2)
            });
            db.Devices.Add(new Device
            {
                SerialNumber = foreignSerial, TenantId = foreignTenantId,
                Status = (short)DeviceStatus.Active,
                DeviceModelId = limitedModel.Id
            });
            await db.SaveChangesAsync();
            unitId = unit.Id;
            var subscriber = new Subscriber
            {
                TenantId = tenantId, OperatingUnitId = unitId, Name = subscriberName,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            };
            db.Subscribers.Add(subscriber);
            await db.SaveChangesAsync();
            subscriberId = subscriber.Id;
            var subscription = new Subscription
            {
                TenantId = tenantId, SubscriberId = subscriber.Id, OperatingUnitId = unitId,
                AccountNumber = accountNumber, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            };
            db.Subscriptions.Add(subscription);
            await db.SaveChangesAsync();
            subscriptionId = subscription.Id;
        }

        using var admin = new HttpClient { BaseAddress = new Uri(httpBase) };
        admin.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);
        try
        {
            using (var models = await admin.GetAsync("/api/v1/meter-models"))
            {
                Assert.Equal(HttpStatusCode.OK, models.StatusCode);
                using var json = JsonDocument.Parse(await models.Content.ReadAsStringAsync());
                var model = Assert.Single(json.RootElement.EnumerateArray(), item =>
                    item.GetProperty("code").GetString() == "electromagnetic-generic-v03");
                Assert.Equal("electromagnetic-generic-v03", model.GetProperty("code").GetString());
                Assert.Equal("electromagnetic", model.GetProperty("technologyCode").GetString());
                Assert.Equal("iranian-electromagnetic-v0.3", model.GetProperty("protocolProfileCode").GetString());
                Assert.True(model.GetProperty("isProtocolSupported").GetBoolean());
                var capabilities = model.GetProperty("capabilities").EnumerateArray()
                    .Select(item => item.GetString()).ToArray();
                Assert.Equal(33, capabilities.Length);
                Assert.Contains("command.read.0x70F2", capabilities);
                Assert.Contains("command.write.0x70DA", capabilities);
                Assert.DoesNotContain("command.write.0x70F2", capabilities);
            }
            using (var modules = await admin.GetAsync("/api/v1/communication-modules"))
            {
                Assert.Equal(HttpStatusCode.OK, modules.StatusCode);
                using var json = JsonDocument.Parse(await modules.Content.ReadAsStringAsync());
                Assert.Equal(new[] { "2g", "4g", "nb-iot" }, json.RootElement.EnumerateArray()
                    .Select(item => item.GetProperty("code").GetString()).OrderBy(code => code).ToArray());
                Assert.All(json.RootElement.EnumerateArray(), item =>
                {
                    Assert.False(item.GetProperty("requiresSimIccid").GetBoolean());
                    Assert.True(item.GetProperty("requiresSimPhoneNumber").GetBoolean());
                });
            }
            using (var unknownModel = await admin.PostAsJsonAsync("/api/v1/meters", new
            {
                serialNumber = $"9985{Random.Shared.NextInt64(0, 100_000_000):D8}",
                tenantCode,
                modelCode = unsupportedModelCode
            }))
                Assert.Equal(HttpStatusCode.BadRequest, unknownModel.StatusCode);
            using (var invalidSerial = await admin.PostAsJsonAsync("/api/v1/meters", new
            {
                serialNumber = "12345678901", tenantCode
            }))
                Assert.Equal(HttpStatusCode.BadRequest, invalidSerial.StatusCode);

            using (var missingModule = await admin.PostAsJsonAsync("/api/v1/meters", new
            {
                serialNumber = $"9987{Random.Shared.NextInt64(0, 100_000_000):D8}", tenantCode
            }))
                Assert.Equal(HttpStatusCode.BadRequest, missingModule.StatusCode);

            using (var commandCatalog = await admin.GetAsync("/api/v1/command-catalog"))
            {
                Assert.Equal(HttpStatusCode.OK, commandCatalog.StatusCode);
                using var json = JsonDocument.Parse(await commandCatalog.Content.ReadAsStringAsync());
                var objects = json.RootElement.GetProperty("objects").EnumerateArray().ToArray();
                var freezeInterval = Assert.Single(objects, item => item.GetProperty("id").GetInt32() == 0xB055);
                Assert.Equal(1, freezeInterval.GetProperty("schema").GetProperty("payloadLength").GetInt32());
                Assert.Equal(new[] { "30", "60", "90", "120" },
                    freezeInterval.GetProperty("schema").GetProperty("allowedValues").EnumerateArray()
                        .Select(item => item.GetString()).ToArray());
                var apn = Assert.Single(objects, item => item.GetProperty("id").GetInt32() == 0x2012);
                Assert.Equal("ascii", apn.GetProperty("schema").GetProperty("format").GetString());
                Assert.Equal(32, apn.GetProperty("schema").GetProperty("payloadLength").GetInt32());
            }
            using (var limitedCatalog = await admin.GetAsync(
                       $"/api/v1/command-catalog?serialNumber={foreignSerial}"))
            {
                Assert.Equal(HttpStatusCode.OK, limitedCatalog.StatusCode);
                using var json = JsonDocument.Parse(await limitedCatalog.Content.ReadAsStringAsync());
                var objects = json.RootElement.GetProperty("objects").EnumerateArray().ToArray();
                var onlySupportedObject = Assert.Single(objects);
                Assert.Equal(0x70F2, onlySupportedObject.GetProperty("id").GetInt32());
                Assert.Equal(new[] { "read" }, onlySupportedObject.GetProperty("modes").EnumerateArray()
                    .Select(item => item.GetString()).ToArray());
                var operations = json.RootElement.GetProperty("operations").EnumerateArray()
                    .Select(item => item.GetProperty("name").GetString()).ToArray();
                Assert.Contains("read", operations);
                Assert.DoesNotContain("write", operations);
            }
            using (var create = await admin.PostAsJsonAsync("/api/v1/meters", new
            {
                serialNumber = meterSerial, tenantCode, operatingUnitId = unitId,
                communicationModuleCode = "4g",
                simPhoneNumber = "+989121234567", simOperator = "mci", maximumAllowedFlowRate = 25.5
            }))
            {
                Assert.Equal(HttpStatusCode.Created, create.StatusCode);
                using var json = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
                Assert.Equal(meterSerial, json.RootElement.GetProperty("serialNumber").GetString());
                Assert.Equal("unknown", json.RootElement.GetProperty("connectionStatus").GetString());
                Assert.Equal(unitId, json.RootElement.GetProperty("operatingUnitId").GetInt64());
                Assert.Equal("4g", json.RootElement.GetProperty("communicationModuleCode").GetString());
                Assert.Null(json.RootElement.GetProperty("communicationIccid").GetString());
                Assert.Equal("+989121234567", json.RootElement.GetProperty("simPhoneNumber").GetString());
                Assert.Equal("mci", json.RootElement.GetProperty("simOperator").GetString());
                Assert.Equal(25.5, json.RootElement.GetProperty("maximumAllowedFlowRate").GetDouble());
                var model = json.RootElement.GetProperty("model");
                Assert.Equal("electromagnetic-generic-v03", model.GetProperty("code").GetString());
                Assert.Equal("electromagnetic", model.GetProperty("technologyCode").GetString());
                Assert.Equal("iranian-electromagnetic-v0.3", model.GetProperty("protocolProfileCode").GetString());
                Assert.True(model.GetProperty("isProtocolSupported").GetBoolean());
                deviceId = json.RootElement.GetProperty("id").GetInt64();
            }
            using (var unknownConnectionList = await admin.GetAsync(
                       $"/api/v2/meters?search={meterSerial}&connectionStatuses=unknown"))
            {
                Assert.True(unknownConnectionList.IsSuccessStatusCode,
                    await unknownConnectionList.Content.ReadAsStringAsync());
                using var json = JsonDocument.Parse(await unknownConnectionList.Content.ReadAsStringAsync());
                var meter = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
                Assert.Equal("unknown", meter.GetProperty("connectionStatus").GetString());
            }

            using (var missingSimPhoneNumber = await admin.PostAsJsonAsync("/api/v1/meters", new
            {
                serialNumber = $"9986{Random.Shared.NextInt64(0, 100_000_000):D8}", tenantCode,
                communicationModuleCode = "nb-iot", communicationIccid = "8986001234567890123"
            }))
                Assert.Equal(HttpStatusCode.BadRequest, missingSimPhoneNumber.StatusCode);
            using (var invalidOptionalIccid = await admin.PostAsJsonAsync("/api/v1/meters", new
            {
                serialNumber = $"9984{Random.Shared.NextInt64(0, 100_000_000):D8}", tenantCode,
                communicationModuleCode = "nb-iot", simPhoneNumber = "09123456789",
                communicationIccid = "ICCID-not-numeric"
            }))
                Assert.Equal(HttpStatusCode.BadRequest, invalidOptionalIccid.StatusCode);

            using (var update = await admin.PutAsJsonAsync($"/api/v1/meters/{meterSerial}", new
            {
                modelCode = "electromagnetic-generic-v03", status = 2,
                communicationModuleCode = "2g",
                simPhoneNumber = "09121112222", simOperator = "irancell", maximumAllowedFlowRate = 30
            }))
            {
                Assert.Equal(HttpStatusCode.OK, update.StatusCode);
                using var json = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
                Assert.Equal(2, json.RootElement.GetProperty("status").GetInt16());
                Assert.Equal("2g", json.RootElement.GetProperty("communicationModuleCode").GetString());
                Assert.Null(json.RootElement.GetProperty("communicationIccid").GetString());
                Assert.Equal("09121112222", json.RootElement.GetProperty("simPhoneNumber").GetString());
                Assert.Equal("irancell", json.RootElement.GetProperty("simOperator").GetString());
                Assert.Equal(30, json.RootElement.GetProperty("maximumAllowedFlowRate").GetDouble());
            }
            using (var missingModuleUpdate = await admin.PutAsJsonAsync($"/api/v1/meters/{meterSerial}", new
                   { modelCode = "electromagnetic-generic-v03", status = 1 }))
                Assert.Equal(HttpStatusCode.BadRequest, missingModuleUpdate.StatusCode);
            using (var invalidModule = await admin.PutAsJsonAsync($"/api/v1/meters/{meterSerial}", new
            {
                modelCode = "electromagnetic-generic-v03", status = 1,
                communicationModuleCode = "ultrasonic-radio", communicationIccid = "123"
            }))
                Assert.Equal(HttpStatusCode.BadRequest, invalidModule.StatusCode);

            using (var duplicate = await admin.PostAsJsonAsync("/api/v1/meters", new
            {
                serialNumber = meterSerial, tenantCode
            }))
                Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

            using (var invalidApnRequest = new HttpRequestMessage(HttpMethod.Post,
                       $"/api/v1/meters/{meterSerial}/commands")
                   {
                       Content = JsonContent.Create(new
                       {
                           operation = "write", objectName = "Apn", value = new string('A', 33)
                       })
                   })
            {
                invalidApnRequest.Headers.Add("Idempotency-Key", $"e2e-apn-{suffix}");
                using var invalidApn = await admin.SendAsync(invalidApnRequest);
                Assert.Equal(HttpStatusCode.BadRequest, invalidApn.StatusCode);
            }
            using (var invalidDestinationRequest = new HttpRequestMessage(HttpMethod.Post,
                       $"/api/v1/meters/{meterSerial}/commands")
                   {
                       Content = JsonContent.Create(new
                       {
                           operation = "write", objectName = "ServerDestination", value = "2001:db8::1:5080"
                       })
                   })
            {
                invalidDestinationRequest.Headers.Add("Idempotency-Key", $"e2e-destination-{suffix}");
                using var invalidDestination = await admin.SendAsync(invalidDestinationRequest);
                Assert.Equal(HttpStatusCode.BadRequest, invalidDestination.StatusCode);
            }

            using (var list = await admin.GetAsync($"/api/v1/meters?search={meterSerial}&limit=1&offset=0"))
            {
                Assert.Equal(HttpStatusCode.OK, list.StatusCode);
                using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("items").GetArrayLength());
                Assert.Equal("electromagnetic-generic-v03", json.RootElement.GetProperty("items")[0]
                    .GetProperty("model").GetProperty("code").GetString());
            }
            using (var invalidAssignment = await admin.PutAsJsonAsync(
                       $"/api/v1/meters/{meterSerial}/assignment", new
                       {
                           subscriptionId = (long?)null, operatingUnitId = unitId,
                           installationLatitude = 35.7, installationLongitude = (double?)null,
                           installationAddress = "Test"
                       }))
                Assert.Equal(HttpStatusCode.BadRequest, invalidAssignment.StatusCode);

            using (var outsideBoundary = await admin.PutAsJsonAsync(
                       $"/api/v1/meters/{meterSerial}/assignment", new
                       {
                           subscriptionId = (long?)null, operatingUnitId = unitId,
                           installationLatitude = 35.7, installationLongitude = 60.0,
                           installationAddress = "Outside test boundary"
                       }))
                Assert.Equal(HttpStatusCode.BadRequest, outsideBoundary.StatusCode);

            using (var insideHole = await admin.PutAsJsonAsync(
                       $"/api/v1/meters/{meterSerial}/assignment", new
                       {
                           subscriptionId = (long?)null, operatingUnitId = unitId,
                           installationLatitude = 35.3, installationLongitude = 50.3,
                           installationAddress = "Inside test hole"
                       }))
                Assert.Equal(HttpStatusCode.BadRequest, insideHole.StatusCode);

            using (var assignment = await admin.PutAsJsonAsync(
                       $"/api/v1/meters/{meterSerial}/assignment", new
                       {
                           subscriptionId = (long?)subscriptionId, operatingUnitId = unitId,
                           installationLatitude = 35.7, installationLongitude = 51.4,
                           installationAddress = "Test address"
                       }))
            {
                Assert.Equal(HttpStatusCode.OK, assignment.StatusCode);
                using var json = JsonDocument.Parse(await assignment.Content.ReadAsStringAsync());
                Assert.Equal("Test address", json.RootElement.GetProperty("installationAddress").GetString());
                Assert.Equal(subscriberName, json.RootElement.GetProperty("subscriberName").GetString());
                Assert.Equal(accountNumber, json.RootElement.GetProperty("accountNumber").GetString());
                Assert.Equal("Meter test unit", json.RootElement.GetProperty("operatingUnitName").GetString());
            }

            var recordedAt = Instant.FromUtc(2026, 10, 26, 10, 15);
            await using (var seed = new WaterMeterDbContext(options))
            {
                var seededDevice = await seed.Devices.SingleAsync(item => item.Id == deviceId);
                seededDevice.LastSeenAt = SystemClock.Instance.GetCurrentInstant();
                seededDevice.LastPositiveCumulative = 123.45;
                seededDevice.LastReverseCumulative = 2.5;
                seededDevice.LastInstantaneousFlow = 0.75;
                seededDevice.LastSignalStrength = 87;
                seededDevice.LastCurrentPeriodAllowedVolumeLiters = 1234567890;
                seed.TelemetryRecords.Add(new TelemetryRecord
                {
                    DeviceId = deviceId, ReportId = $"meter-api-{suffix}", RecordedAt = recordedAt,
                    TerminalTime = recordedAt, MainVoltage = 3.6, BackupVoltage = 3.4,
                    SignalStrength = 88, PositiveCumulative = 12.5, ReverseCumulative = 0.5,
                    InstantaneousFlow = 1.25, RemainingAmount = 20, PumpRunningTime = 2,
                    CurrentPeriodAllowedVolumeLiters = 1234567890,
                    RemainingAllowance = 15, AdditionalUsage = 0.25, MaxDailyTraffic = 2.5,
                    AvgDailyFlowRate = 1.1
                });
                seed.HourlyWaterUsages.Add(new HourlyWaterUsage
                {
                    DeviceId = deviceId, HourStart = Instant.FromUtc(2026, 10, 26, 10, 0),
                    FirstReadingAt = recordedAt, LastReadingAt = recordedAt,
                    InitialPositiveCumulative = 12, FinalPositiveCumulative = 12.5,
                    InitialReverseCumulative = 0.5, FinalReverseCumulative = 0.5,
                    PositiveUsage = 0.5, ReverseUsage = 0, NetUsage = 0.5, SampleCount = 2
                });
                seed.DailyWaterUsages.Add(new DailyWaterUsage
                {
                    DeviceId = deviceId, UsageDate = new LocalDate(2026, 10, 26),
                    FirstReadingAt = recordedAt, LastReadingAt = recordedAt,
                    InitialPositiveCumulative = 12, FinalPositiveCumulative = 12.5,
                    InitialReverseCumulative = 0.5, FinalReverseCumulative = 0.5,
                    PositiveUsage = 0.5, ReverseUsage = 0, NetUsage = 0.5, SampleCount = 2
                });
                seed.MonthlyWaterUsages.Add(new MonthlyWaterUsage
                {
                    DeviceId = deviceId, UsageYear = 2026, UsageMonth = 10,
                    FirstReadingAt = recordedAt, LastReadingAt = recordedAt,
                    InitialPositiveCumulative = 12, FinalPositiveCumulative = 12.5,
                    InitialReverseCumulative = 0.5, FinalReverseCumulative = 0.5,
                    PositiveUsage = 0.5, ReverseUsage = 0, NetUsage = 0.5, SampleCount = 2
                });
                seed.DeviceAlarmSnapshots.Add(new DeviceAlarmSnapshot
                {
                    DeviceId = deviceId, UpdatedAt = recordedAt, LowBattery = true, Backflow = true,
                    PumpOff = true, ExternalPowerConnected = true
                });
                seed.DeviceSettingSnapshots.Add(new DeviceSettingSnapshot
                {
                    DeviceId = deviceId, CommandId = 0x70DA, RawValue = [0x01],
                    ValueType = "enum", ValueJson = "{\"code\":1,\"label\":\"Lock Open (Valve Closed)\"}",
                    ObservedAt = recordedAt
                });
                seed.AlarmStatusLogs.Add(new AlarmStatusLog
                {
                    DeviceId = deviceId, ReportId = $"meter-api-alarm-{suffix}", Timestamp = recordedAt,
                    LogType = "Alarm", Code = "LowBattery", IsActive = true
                });
                seed.AlarmStatusLogs.Add(new AlarmStatusLog
                {
                    DeviceId = deviceId, ReportId = $"meter-api-event-{suffix}", Timestamp = recordedAt,
                    LogType = "Event", Code = "0x70EE", IsActive = true, Description = "Test event"
                });
                seed.DeviceCommandLogs.Add(new DeviceCommandLog
                {
                    DeviceId = deviceId, FunctionCode = 0x40, CommandId = 123,
                    Status = DeviceCommandStatus.Pending, RequestedBy = readerName,
                    CreatedAt = recordedAt, SentAt = recordedAt
                });
                await seed.SaveChangesAsync();
            }

            await using (var verifyReading = new WaterMeterDbContext(options))
            {
                var from = Instant.FromUtc(2026, 10, 26, 10, 0);
                var latest = await verifyReading.TelemetryRecords.Where(item => item.DeviceId == deviceId)
                    .Select(item => (Instant?)item.RecordedAt).MaxAsync();
                Assert.Equal(recordedAt, latest);
                var matchingDevices = await verifyReading.Devices.Where(item => item.Id == deviceId)
                    .Where(item => verifyReading.TelemetryRecords.Where(reading => reading.DeviceId == item.Id)
                        .Select(reading => (Instant?)reading.RecordedAt).Max() >= from)
                    .CountAsync();
                Assert.Equal(1, matchingDevices);
            }

            foreach (var filter in new[]
                     {
                         "modelCode=electromagnetic-generic-v03", "simOperator=irancell",
                         "lastReadingFrom=2026-10-26T10:00:00Z", "lastReadingTo=2026-10-26T11:00:00Z",
                         "minimumAlertCount=3", "maximumAlertCount=3"
                     })
            {
                using var singleFilter = await admin.GetAsync($"/api/v1/meters?search={meterSerial}&{filter}");
                Assert.Equal(HttpStatusCode.OK, singleFilter.StatusCode);
                var responseBody = await singleFilter.Content.ReadAsStringAsync();
                using var json = JsonDocument.Parse(responseBody);
                Assert.True(json.RootElement.GetProperty("total").GetInt32() == 1,
                    $"Meter filter {filter} returned {responseBody}");
            }
            using (var filteredList = await admin.GetAsync(
                       $"/api/v1/meters?search={meterSerial}&modelCode=electromagnetic-generic-v03" +
                       "&simOperator=irancell&lastReadingFrom=2026-10-26T10:00:00Z" +
                       "&lastReadingTo=2026-10-26T11:00:00Z&minimumAlertCount=3&maximumAlertCount=3"))
            {
                Assert.Equal(HttpStatusCode.OK, filteredList.StatusCode);
                using var json = JsonDocument.Parse(await filteredList.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
            }
            using (var multiFilteredList = await admin.GetAsync(
                       $"/api/v2/meters?statuses=1&statuses=2&operatingUnitIds={unitId}" +
                       $"&subscriberIds={subscriberId}&communicationModuleCodes=2g&communicationModuleCodes=4g" +
                       "&modelCodes=electromagnetic-generic-v03&simOperators=irancell&sortBy=status&sortDirection=desc"))
            {
                Assert.Equal(HttpStatusCode.OK, multiFilteredList.StatusCode);
                using var json = JsonDocument.Parse(await multiFilteredList.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal(meterSerial, json.RootElement.GetProperty("items")[0]
                    .GetProperty("serialNumber").GetString());
            }

            using (var searchableList = await admin.GetAsync(
                       $"/api/v1/meters?search={Uri.EscapeDataString(subscriberName)}&recentlySeen=true" +
                       "&connectionStatuses=stable"))
            {
                Assert.Equal(HttpStatusCode.OK, searchableList.StatusCode);
                using var json = JsonDocument.Parse(await searchableList.Content.ReadAsStringAsync());
                var meter = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
                Assert.Equal(meterSerial, meter.GetProperty("serialNumber").GetString());
                Assert.True(meter.GetProperty("recentlySeen").GetBoolean());
                Assert.Equal("stable", meter.GetProperty("connectionStatus").GetString());
                Assert.Equal(45, meter.GetProperty("recentWithinMinutes").GetInt32());
                Assert.Equal(123.45, meter.GetProperty("positiveCumulative").GetDouble());
                Assert.Equal(87, meter.GetProperty("signalStrength").GetInt32());
                Assert.Contains("LowBattery", meter.GetProperty("activeAlarmCodes").EnumerateArray()
                    .Select(item => item.GetString()));
            }

            using (var monitoring = await admin.GetAsync($"/api/v1/meters/{meterSerial}/monitoring"))
            {
                Assert.Equal(HttpStatusCode.OK, monitoring.StatusCode);
                using var json = JsonDocument.Parse(await monitoring.Content.ReadAsStringAsync());
                Assert.Equal(recordedAt.ToString(), json.RootElement.GetProperty("latestTelemetry")
                    .GetProperty("recordedAt").GetString());
                Assert.Equal(1234567890, json.RootElement.GetProperty("latestTelemetry")
                    .GetProperty("currentPeriodAllowedVolumeLiters").GetDouble());
                Assert.Contains("LowBattery", json.RootElement.GetProperty("activeAlarms")
                    .EnumerateArray().Select(item => item.GetString()));
                Assert.True(json.RootElement.GetProperty("pumpOff").GetBoolean());
                Assert.True(json.RootElement.GetProperty("externalPowerConnected").GetBoolean());
                var valveState = json.RootElement.GetProperty("valveState");
                Assert.Equal(1, valveState.GetProperty("code").GetInt32());
                Assert.Equal("Lock Open (Valve Closed)", valveState.GetProperty("label").GetString());
                Assert.Equal(recordedAt.ToString(), valveState.GetProperty("observedAt").GetString());
            }
            using (var telemetry = await admin.GetAsync(
                       $"/api/v1/meters/{meterSerial}/telemetry?from=2026-10-26T10:00:00Z&to=2026-10-26T11:00:00Z"))
            {
                Assert.Equal(HttpStatusCode.OK, telemetry.StatusCode);
                using var json = JsonDocument.Parse(await telemetry.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal(88, json.RootElement.GetProperty("items")[0].GetProperty("signalStrength").GetInt32());
                Assert.Equal(1234567890, json.RootElement.GetProperty("items")[0]
                    .GetProperty("currentPeriodAllowedVolumeLiters").GetDouble());
            }
            foreach (var granularity in new[] { "hourly", "daily", "monthly" })
            {
                using var usage = await admin.GetAsync($"/api/v1/meters/{meterSerial}/usage?granularity={granularity}" +
                    "&from=2026-10-26T00:00:00Z&to=2026-10-27T00:00:00Z");
                Assert.Equal(HttpStatusCode.OK, usage.StatusCode);
                using var json = JsonDocument.Parse(await usage.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal(0.5, json.RootElement.GetProperty("items")[0].GetProperty("positiveUsage").GetDouble());
            }
            using (var offsetUsage = await admin.GetAsync(
                       $"/api/v1/meters/{meterSerial}/usage?granularity=daily" +
                       "&from=2026-10-26T03:30:00%2B03:30&to=2026-10-27T03:30:00%2B03:30"))
            {
                var responseBody = await offsetUsage.Content.ReadAsStringAsync();
                Assert.True(offsetUsage.StatusCode == HttpStatusCode.OK,
                    $"Offset timestamp range was rejected: {responseBody}");
                using var json = JsonDocument.Parse(responseBody);
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal("2026-10-26", json.RootElement.GetProperty("items")[0]
                    .GetProperty("period").GetString());
            }
            using (var alarms = await admin.GetAsync($"/api/v1/meters/{meterSerial}/alarms"))
            {
                Assert.Equal(HttpStatusCode.OK, alarms.StatusCode);
                using var json = JsonDocument.Parse(await alarms.Content.ReadAsStringAsync());
                Assert.Contains("Backflow", json.RootElement.GetProperty("active").EnumerateArray()
                    .Select(item => item.GetString()));
                Assert.Equal(1, json.RootElement.GetProperty("history").GetProperty("total").GetInt32());
            }
            using (var firstAlertPage = await admin.GetAsync(
                       $"/api/v2/alerts?view=active&serialNumber={meterSerial}&limit=1&offset=0"))
            {
                Assert.Equal(HttpStatusCode.OK, firstAlertPage.StatusCode);
                using var json = JsonDocument.Parse(await firstAlertPage.Content.ReadAsStringAsync());
                Assert.Equal(3, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("items").GetArrayLength());
                Assert.Equal(1, json.RootElement.GetProperty("limit").GetInt32());
                Assert.Equal(meterSerial, json.RootElement.GetProperty("items")[0]
                    .GetProperty("serialNumber").GetString());
                Assert.True(json.RootElement.GetProperty("items")[0].GetProperty("isActive").GetBoolean());
            }
            string firstAlertId;
            using (var firstPage = await admin.GetAsync(
                       $"/api/v2/alerts?view=active&serialNumber={meterSerial}&limit=1&offset=0"))
            {
                using var json = JsonDocument.Parse(await firstPage.Content.ReadAsStringAsync());
                firstAlertId = json.RootElement.GetProperty("items")[0].GetProperty("id").GetString()!;
            }
            using (var secondAlertPage = await admin.GetAsync(
                       $"/api/v2/alerts?view=active&serialNumber={meterSerial}&limit=1&offset=1"))
            {
                Assert.Equal(HttpStatusCode.OK, secondAlertPage.StatusCode);
                using var json = JsonDocument.Parse(await secondAlertPage.Content.ReadAsStringAsync());
                Assert.Equal(3, json.RootElement.GetProperty("total").GetInt32());
                Assert.NotEqual(firstAlertId, json.RootElement.GetProperty("items")[0]
                    .GetProperty("id").GetString());
            }
            using (var filteredAlertHistory = await admin.GetAsync(
                       $"/api/v2/alerts?view=history&code=LowBattery&serialNumber={meterSerial}" +
                       "&from=2026-10-26T10:00:00Z&to=2026-10-26T11:00:00Z"))
            {
                Assert.Equal(HttpStatusCode.OK, filteredAlertHistory.StatusCode);
                using var json = JsonDocument.Parse(await filteredAlertHistory.Content.ReadAsStringAsync());
                var alert = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal("LowBattery", alert.GetProperty("code").GetString());
            }
            using (var invalidAlertView = await admin.GetAsync("/api/v2/alerts?view=unknown"))
                Assert.Equal(HttpStatusCode.BadRequest, invalidAlertView.StatusCode);
            using (var allAlertSources = await admin.GetAsync(
                       $"/api/v2/alerts?view=all&serialNumber={meterSerial}&limit=10"))
            {
                Assert.Equal(HttpStatusCode.OK, allAlertSources.StatusCode);
                using var json = JsonDocument.Parse(await allAlertSources.Content.ReadAsStringAsync());
                Assert.Equal(4, json.RootElement.GetProperty("total").GetInt32());
            }
            var allAlertPageIds = new HashSet<string>(StringComparer.Ordinal);
            for (var alertOffset = 0; alertOffset < 4; alertOffset++)
            {
                using var allAlertPage = await admin.GetAsync(
                    $"/api/v2/alerts?view=all&serialNumber={meterSerial}&limit=1&offset={alertOffset}");
                Assert.Equal(HttpStatusCode.OK, allAlertPage.StatusCode);
                using var json = JsonDocument.Parse(await allAlertPage.Content.ReadAsStringAsync());
                Assert.Equal(4, json.RootElement.GetProperty("total").GetInt32());
                var alert = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
                Assert.True(allAlertPageIds.Add(alert.GetProperty("id").GetString()!));
            }
            Assert.Equal(4, allAlertPageIds.Count);
            using (var events = await admin.GetAsync($"/api/v1/meters/{meterSerial}/events"))
            {
                Assert.Equal(HttpStatusCode.OK, events.StatusCode);
                using var json = JsonDocument.Parse(await events.Content.ReadAsStringAsync());
                Assert.Equal("Test event", json.RootElement.GetProperty("items")[0]
                    .GetProperty("description").GetString());
            }

            string readerInitialPassword;
            using (var createReader = await admin.PostAsJsonAsync("/api/v1/users", new
            {
                username = readerName, role = "customer",
                tenantCode, operatingUnitIds = new[] { unitId },
                fullName = "Meter API reader", mobilePhone = readerMobilePhone
            }))
            {
                Assert.Equal(HttpStatusCode.Created, createReader.StatusCode);
                using var json = JsonDocument.Parse(await createReader.Content.ReadAsStringAsync());
                userId = json.RootElement.GetProperty("id").GetInt64();
                readerInitialPassword = json.RootElement.GetProperty("initialPassword").GetString()!;
            }

            using var reader = new HttpClient { BaseAddress = new Uri(httpBase) };
            await LoginAsync(reader, readerName, readerInitialPassword);
            using (var initialPasswordChange = await reader.PostAsJsonAsync(
                "/api/v1/auth/password", new { newPassword = readerPassword }))
                Assert.Equal(HttpStatusCode.NoContent, initialPasswordChange.StatusCode);

            await using (var connectionDb = new WaterMeterDbContext(options))
            {
                var connectionMeter = await connectionDb.Devices.SingleAsync(item => item.Id == deviceId);
                connectionMeter.LastSeenAt = null;
                await connectionDb.SaveChangesAsync();
            }
            using (var unknownConnectionsDashboard = await reader.GetAsync(
                       "/api/v2/dashboard?from=2026-10-26T00:00:00Z&to=2026-10-27T00:00:00Z" +
                       $"&granularity=daily&operatingUnitId={unitId}"))
            {
                Assert.Equal(HttpStatusCode.OK, unknownConnectionsDashboard.StatusCode);
                using var json = JsonDocument.Parse(await unknownConnectionsDashboard.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("unknownConnectionMeters").GetInt32());
                Assert.Equal(0, json.RootElement.GetProperty("stableConnectionMeters").GetInt32());
                Assert.Equal(0, json.RootElement.GetProperty("unstableConnectionMeters").GetInt32());
            }
            await using (var connectionDb = new WaterMeterDbContext(options))
            {
                var connectionMeter = await connectionDb.Devices.SingleAsync(item => item.Id == deviceId);
                connectionMeter.LastSeenAt = SystemClock.Instance.GetCurrentInstant();
                await connectionDb.SaveChangesAsync();
            }
            using (var dashboard = await reader.GetAsync(
                       "/api/v1/dashboard?from=2026-10-26T00:00:00Z&to=2026-10-27T00:00:00Z" +
                       $"&granularity=daily&operatingUnitId={unitId}"))
            {
                Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
                using var json = JsonDocument.Parse(await dashboard.Content.ReadAsStringAsync());
                Assert.Equal(unitId, json.RootElement.GetProperty("operatingUnitId").GetInt64());
                Assert.Equal(1, json.RootElement.GetProperty("totalMeters").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("recentlySeenMeters").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("stableConnectionMeters").GetInt32());
                Assert.Equal(0, json.RootElement.GetProperty("unstableConnectionMeters").GetInt32());
                Assert.Equal(0, json.RootElement.GetProperty("unknownConnectionMeters").GetInt32());
                Assert.Equal(3, json.RootElement.GetProperty("activeAlarmCount").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("consumption").GetArrayLength());
                Assert.Equal(0.5, json.RootElement.GetProperty("consumption")[0]
                    .GetProperty("positiveUsage").GetDouble());
                Assert.Equal(meterSerial, json.RootElement.GetProperty("recentAlarms")[0]
                    .GetProperty("serialNumber").GetString());
                Assert.Equal(123, json.RootElement.GetProperty("recentOperations")[0]
                    .GetProperty("commandId").GetInt32());
                Assert.Equal(readerName, json.RootElement.GetProperty("recentOperations")[0]
                    .GetProperty("requestedBy").GetString());
            }
            using var submitQueuedCommand = new HttpRequestMessage(HttpMethod.Post,
                $"/api/v2/meters/{meterSerial}/requests")
            {
                Content = JsonContent.Create(new
                {
                    functionCode = 4,
                    commands = new[] { new { commandId = 0x70F2, payloadBase64 = (string?)null } }
                })
            };
            submitQueuedCommand.Headers.Add("Idempotency-Key", $"e2e-cancel-{suffix}");
            using (var submitted = await admin.SendAsync(submitQueuedCommand))
            {
                Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
                using var submittedJson = JsonDocument.Parse(await submitted.Content.ReadAsStringAsync());
                long queuedRequestId = submittedJson.RootElement.GetProperty("requestId").GetInt64();

                using var deniedCancellation = await reader.PutAsync(
                    $"/api/v2/requests/{queuedRequestId}/cancellation", content: null);
                Assert.Equal(HttpStatusCode.Forbidden, deniedCancellation.StatusCode);

                using var cancelled = await admin.PutAsync(
                    $"/api/v2/requests/{queuedRequestId}/cancellation", content: null);
                Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
                using var cancelledJson = JsonDocument.Parse(await cancelled.Content.ReadAsStringAsync());
                Assert.Equal("Cancelled", cancelledJson.RootElement.GetProperty("status").GetString());
                Assert.False(cancelledJson.RootElement.GetProperty("alreadyCancelled").GetBoolean());

                using var repeatedCancellation = await admin.PutAsync(
                    $"/api/v2/requests/{queuedRequestId}/cancellation", content: null);
                Assert.Equal(HttpStatusCode.OK, repeatedCancellation.StatusCode);
                using var repeatedJson = JsonDocument.Parse(await repeatedCancellation.Content.ReadAsStringAsync());
                Assert.True(repeatedJson.RootElement.GetProperty("alreadyCancelled").GetBoolean());

                using var cancelledDetails = await reader.GetAsync($"/api/v2/requests/{queuedRequestId}");
                Assert.Equal(HttpStatusCode.OK, cancelledDetails.StatusCode);
                using var detailsJson = JsonDocument.Parse(await cancelledDetails.Content.ReadAsStringAsync());
                Assert.Equal("Cancelled", detailsJson.RootElement.GetProperty("status").GetString());
                Assert.Null(detailsJson.RootElement.GetProperty("nextActionAt").GetString());
            }
            await using (var connectionDb = new WaterMeterDbContext(options))
            {
                var connectionMeter = await connectionDb.Devices.SingleAsync(item => item.Id == deviceId);
                connectionMeter.LastSeenAt = SystemClock.Instance.GetCurrentInstant() - Duration.FromHours(2);
                await connectionDb.SaveChangesAsync();
            }
            using (var unstableConnectionsDashboard = await reader.GetAsync(
                       "/api/v2/dashboard?from=2026-10-26T00:00:00Z&to=2026-10-27T00:00:00Z" +
                       $"&granularity=daily&operatingUnitId={unitId}"))
            {
                Assert.Equal(HttpStatusCode.OK, unstableConnectionsDashboard.StatusCode);
                using var json = JsonDocument.Parse(await unstableConnectionsDashboard.Content.ReadAsStringAsync());
                Assert.Equal(0, json.RootElement.GetProperty("stableConnectionMeters").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("unstableConnectionMeters").GetInt32());
                Assert.Equal(0, json.RootElement.GetProperty("unknownConnectionMeters").GetInt32());
            }
            await using (var connectionDb = new WaterMeterDbContext(options))
            {
                var connectionMeter = await connectionDb.Devices.SingleAsync(item => item.Id == deviceId);
                connectionMeter.LastSeenAt = SystemClock.Instance.GetCurrentInstant();
                await connectionDb.SaveChangesAsync();
            }
            using (var foreignUnitDashboard = await reader.GetAsync(
                       "/api/v1/dashboard?from=2026-10-26T00:00:00Z&to=2026-10-27T00:00:00Z" +
                       "&granularity=daily&operatingUnitId=999999999"))
                Assert.Equal(HttpStatusCode.Forbidden, foreignUnitDashboard.StatusCode);
            using (var configuredDashboard = await reader.GetAsync(
                       "/api/v1/dashboard?from=2026-10-26T00:00:00Z&to=2026-10-27T00:00:00Z" +
                       "&granularity=daily"))
            {
                Assert.Equal(HttpStatusCode.OK, configuredDashboard.StatusCode);
                using var json = JsonDocument.Parse(await configuredDashboard.Content.ReadAsStringAsync());
                Assert.Equal(45, json.RootElement.GetProperty("recentWithinMinutes").GetInt32());
                Assert.Equal(1, json.RootElement.GetProperty("recentlySeenMeters").GetInt32());
            }
            foreach (var resolution in new[] { "hourly", "monthly" })
            {
                using var dashboard = await reader.GetAsync(
                    $"/api/v1/dashboard?from=2026-10-26T00:00:00Z&to=2026-10-27T00:00:00Z" +
                    $"&granularity={resolution}");
                Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
                using var json = JsonDocument.Parse(await dashboard.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("consumption").GetArrayLength());
                Assert.Equal(0.5, json.RootElement.GetProperty("consumption")[0]
                    .GetProperty("positiveUsage").GetDouble());
            }
            using (var ownMeter = await reader.GetAsync($"/api/v1/meters/{meterSerial}"))
            {
                Assert.Equal(HttpStatusCode.OK, ownMeter.StatusCode);
                using var json = JsonDocument.Parse(await ownMeter.Content.ReadAsStringAsync());
                Assert.Equal("stable", json.RootElement.GetProperty("connectionStatus").GetString());
            }
            using (var scopedAlerts = await reader.GetAsync(
                       $"/api/v2/alerts?view=active&serialNumber={meterSerial}&operatingUnitId={unitId}&limit=1"))
            {
                Assert.Equal(HttpStatusCode.OK, scopedAlerts.StatusCode);
                using var json = JsonDocument.Parse(await scopedAlerts.Content.ReadAsStringAsync());
                Assert.Equal(3, json.RootElement.GetProperty("total").GetInt32());
                Assert.Equal(unitId, json.RootElement.GetProperty("items")[0]
                    .GetProperty("operatingUnitId").GetInt64());
            }
            using (var foreignScopedAlerts = await reader.GetAsync(
                       $"/api/v2/alerts?view=all&serialNumber={foreignSerial}"))
            {
                Assert.Equal(HttpStatusCode.OK, foreignScopedAlerts.StatusCode);
                using var json = JsonDocument.Parse(await foreignScopedAlerts.Content.ReadAsStringAsync());
                Assert.Equal(0, json.RootElement.GetProperty("total").GetInt32());
            }
            using (var outOfScopeAlerts = await reader.GetAsync(
                       $"/api/v2/alerts?operatingUnitId={unitId + 100000}"))
                Assert.Equal(HttpStatusCode.Forbidden, outOfScopeAlerts.StatusCode);
            using (var operations = await reader.GetAsync(
                       $"/api/v1/meters/{meterSerial}/operations?limit=1&offset=0&status=Pending" +
                       "&from=2026-10-26T10:00:00Z&to=2026-10-26T11:00:00Z"))
            {
                Assert.Equal(HttpStatusCode.OK, operations.StatusCode);
                using var json = JsonDocument.Parse(await operations.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                var operation = json.RootElement.GetProperty("items")[0];
                Assert.Equal(readerName, operation.GetProperty("requestedBy").GetString());
                Assert.Equal(0, operation.GetProperty("attemptCount").GetInt32());
                Assert.True(operation.TryGetProperty("sentAt", out _));
                long operationId = operation.GetProperty("id").GetInt64();
                Assert.False(operation.TryGetProperty("requestPayload", out _));
                using var requestDetails = await reader.GetAsync($"/api/v2/requests/{operationId}");
                Assert.Equal(HttpStatusCode.OK, requestDetails.StatusCode);
                using var requestJson = JsonDocument.Parse(await requestDetails.Content.ReadAsStringAsync());
                Assert.Equal("Pending", requestJson.RootElement.GetProperty("status").GetString());
                Assert.True(requestJson.RootElement.TryGetProperty("nextActionAt", out _));
                Assert.Equal(0, requestJson.RootElement.GetProperty("attempts").GetArrayLength());
                using var sentCancellation = await admin.PutAsync(
                    $"/api/v2/requests/{operationId}/cancellation", content: null);
                Assert.Equal(HttpStatusCode.Conflict, sentCancellation.StatusCode);
                using var sentCancellationJson = JsonDocument.Parse(await sentCancellation.Content.ReadAsStringAsync());
                Assert.Equal("command_already_dispatched",
                    sentCancellationJson.RootElement.GetProperty("code").GetString());
            }
            using (var invalidOperations = await reader.GetAsync(
                       $"/api/v1/meters/{meterSerial}/operations?status=unknown"))
                Assert.Equal(HttpStatusCode.BadRequest, invalidOperations.StatusCode);
            foreach (var path in new[]
                     {
                         $"/api/v1/meters/{meterSerial}/monitoring",
                         $"/api/v1/meters/{meterSerial}/telemetry?from=2026-10-26T10:00:00Z&to=2026-10-26T11:00:00Z",
                         $"/api/v1/meters/{meterSerial}/usage?granularity=daily&from=2026-10-26T00:00:00Z&to=2026-10-27T00:00:00Z",
                         $"/api/v1/meters/{meterSerial}/alarms",
                         $"/api/v1/meters/{meterSerial}/events",
                         $"/api/v1/meters/{meterSerial}/operations"
                     })
            {
                using var scopedRead = await reader.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, scopedRead.StatusCode);
            }
            using (var foreignMeter = await reader.GetAsync($"/api/v1/meters/{foreignSerial}"))
                Assert.Equal(HttpStatusCode.NotFound, foreignMeter.StatusCode);
            using (var foreignMonitoring = await reader.GetAsync($"/api/v1/meters/{foreignSerial}/monitoring"))
                Assert.Equal(HttpStatusCode.NotFound, foreignMonitoring.StatusCode);
            using (var foreignOperations = await reader.GetAsync($"/api/v1/meters/{foreignSerial}/operations"))
                Assert.Equal(HttpStatusCode.NotFound, foreignOperations.StatusCode);
            using (var foreignCatalog = await reader.GetAsync(
                       $"/api/v1/command-catalog?serialNumber={foreignSerial}"))
                Assert.Equal(HttpStatusCode.NotFound, foreignCatalog.StatusCode);
            using (var foreignList = await reader.GetAsync($"/api/v1/meters?search={foreignSerial}"))
            {
                Assert.Equal(HttpStatusCode.OK, foreignList.StatusCode);
                using var json = JsonDocument.Parse(await foreignList.Content.ReadAsStringAsync());
                Assert.Equal(0, json.RootElement.GetProperty("total").GetInt32());
            }
            using (var archive = await admin.DeleteAsync($"/api/v1/meters/{meterSerial}"))
                Assert.Equal(HttpStatusCode.NoContent, archive.StatusCode);
            using (var archived = await admin.GetAsync($"/api/v1/meters?archived=true&search={meterSerial}"))
            {
                Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
                using var json = JsonDocument.Parse(await archived.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
                Assert.True(json.RootElement.GetProperty("items")[0].GetProperty("isArchived").GetBoolean());
            }
            using (var hiddenMeter = await admin.GetAsync($"/api/v1/meters/{meterSerial}"))
                Assert.Equal(HttpStatusCode.NotFound, hiddenMeter.StatusCode);
            using (var restore = await admin.PatchAsJsonAsync($"/api/v2/meters/{meterSerial}", new { isArchived = false }))
                Assert.Equal(HttpStatusCode.NoContent, restore.StatusCode);
            using (var restoredMeter = await admin.GetAsync($"/api/v1/meters/{meterSerial}"))
                Assert.Equal(HttpStatusCode.OK, restoredMeter.StatusCode);
            await using (var staleDb = new WaterMeterDbContext(options))
            {
                var staleMeter = await staleDb.Devices.SingleAsync(item => item.SerialNumber == meterSerial);
                staleMeter.LastSeenAt = SystemClock.Instance.GetCurrentInstant() - Duration.FromHours(2);
                await staleDb.SaveChangesAsync();
            }
            using (var staleResponse = await admin.GetAsync(
                       $"/api/v1/meters/{meterSerial}"))
            {
                Assert.Equal(HttpStatusCode.OK, staleResponse.StatusCode);
                using var json = JsonDocument.Parse(await staleResponse.Content.ReadAsStringAsync());
                Assert.Equal("unstable", json.RootElement.GetProperty("connectionStatus").GetString());
                Assert.False(json.RootElement.GetProperty("recentlySeen").GetBoolean());
            }
            using (var unstableConnectionList = await admin.GetAsync(
                       $"/api/v2/meters?search={meterSerial}&connectionStatuses=unstable"))
            {
                Assert.Equal(HttpStatusCode.OK, unstableConnectionList.StatusCode);
                using var json = JsonDocument.Parse(await unstableConnectionList.Content.ReadAsStringAsync());
                Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
            }
        }
        finally
        {
            await using var cleanup = new WaterMeterDbContext(options);
            if (userId != 0)
            {
                await cleanup.ApiUserSessions.Where(item => item.UserId == userId).ExecuteDeleteAsync();
                await cleanup.ApiUserOperatingUnits.Where(item => item.ApiUserId == userId).ExecuteDeleteAsync();
                await cleanup.ApiUsers.Where(item => item.Id == userId).ExecuteDeleteAsync();
            }
            await cleanup.Devices.Where(item => item.SerialNumber == meterSerial || item.SerialNumber == foreignSerial)
                .ExecuteDeleteAsync();
            await cleanup.Subscriptions.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
            await cleanup.Subscribers.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
            await cleanup.DeviceModels.Where(item => item.Code == unsupportedModelCode || item.Code == limitedModelCode)
                .ExecuteDeleteAsync();
            await cleanup.OperatingUnits.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
            await cleanup.Tenants.Where(item => item.Id == tenantId || item.Id == foreignTenantId).ExecuteDeleteAsync();
        }
    }

    private static Tenant NewTenant(string code, string name) => new()
    {
        Code = code, Name = name, Status = TenantStatus.Active, TimeZone = "UTC", CreatedAt = DateTime.UtcNow
    };

    private static async Task LoginAsync(HttpClient client, string username, string password)
    {
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { username, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var json = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            json.RootElement.GetProperty("accessToken").GetString());
    }

    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"{name} must identify the isolated test environment.");

    private static void ValidateTestTargets(string connectionString, string httpBase)
    {
        var parsed = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Contains(parsed.Host, new[] { "127.0.0.1", "postgres-test" });
        Assert.Equal(parsed.Host == "127.0.0.1" ? 55432 : 5432, parsed.Port);
        Assert.Equal("mdm_test", parsed.Database);
        Assert.Equal("mdm_test", parsed.Username);
        Assert.Equal("mdm_test_only_password", parsed.Password);
        var uri = new Uri(httpBase);
        Assert.Contains(uri.Host, new[] { "127.0.0.1", "localhost", "worker-test" });
        Assert.Contains(uri.Port, new[] { 5080, 25080, 25081 });
    }
}
