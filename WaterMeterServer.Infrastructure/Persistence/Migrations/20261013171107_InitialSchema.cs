using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "communication_logs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MeterId = table.Column<string>(type: "text", nullable: true),
                    ConnectionId = table.Column<string>(type: "text", nullable: false),
                    Direction = table.Column<string>(type: "text", nullable: false),
                    RawData = table.Column<byte[]>(type: "bytea", nullable: false),
                    FrameType = table.Column<byte>(type: "smallint", nullable: true),
                    ProtocolVersion = table.Column<byte>(type: "smallint", nullable: true),
                    ControlCode = table.Column<byte>(type: "smallint", nullable: true),
                    Mid = table.Column<byte>(type: "smallint", nullable: true),
                    SessionId = table.Column<long>(type: "bigint", nullable: true),
                    FrameNumber = table.Column<int>(type: "integer", nullable: true),
                    RequestSequence = table.Column<int>(type: "integer", nullable: true),
                    FunctionCode = table.Column<byte>(type: "smallint", nullable: true),
                    Result = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ErrorReason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    ProcessingDurationMs = table.Column<long>(type: "bigint", nullable: true),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_communication_logs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "firmware_versions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VersionString = table.Column<string>(type: "text", nullable: false),
                    BinaryData = table.Column<byte[]>(type: "bytea", nullable: false),
                    FileSize = table.Column<int>(type: "integer", nullable: false),
                    Crc32 = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_firmware_versions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FirmwareUpgradeRequests",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MeterId = table.Column<string>(type: "text", nullable: false),
                    TargetVersion = table.Column<string>(type: "text", nullable: false),
                    FilePath = table.Column<string>(type: "text", nullable: false),
                    FileSize = table.Column<int>(type: "integer", nullable: false),
                    FileCrc32 = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    CurrentOffset = table.Column<int>(type: "integer", nullable: false),
                    ChunkSize = table.Column<int>(type: "integer", nullable: false),
                    RetryCount = table.Column<int>(type: "integer", nullable: false),
                    MaxRetries = table.Column<int>(type: "integer", nullable: false),
                    LastErrorMessage = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastUpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FirmwareUpgradeRequests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "system_event_logs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Level = table.Column<int>(type: "integer", nullable: false),
                    Category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Message = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    ExceptionDetails = table.Column<string>(type: "text", nullable: true),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_system_event_logs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Tenants",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Code = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<byte>(type: "smallint", nullable: false),
                    TimeZone = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tenants", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "devices",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SerialNumber = table.Column<string>(type: "text", nullable: false),
                    DeviceUid = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<short>(type: "smallint", nullable: false),
                    LastSeenAt = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    FirmwareVersion = table.Column<string>(type: "text", nullable: true),
                    LastSessionId = table.Column<long>(type: "bigint", nullable: false),
                    HardwareVersion = table.Column<string>(type: "text", nullable: true),
                    CommunicationIccid = table.Column<string>(type: "text", nullable: true),
                    LastFirmwareUpdateAt = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    IsUpgradePending = table.Column<bool>(type: "boolean", nullable: false),
                    HasPendingCommands = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    TenantId = table.Column<long>(type: "bigint", nullable: true),
                    LastMainVoltage = table.Column<double>(type: "double precision", nullable: true),
                    LastBackupVoltage = table.Column<double>(type: "double precision", nullable: true),
                    LastSignalStrength = table.Column<int>(type: "integer", nullable: true),
                    LastPositiveCumulative = table.Column<double>(type: "double precision", nullable: true),
                    LastReverseCumulative = table.Column<double>(type: "double precision", nullable: true),
                    LastInstantaneousFlow = table.Column<double>(type: "double precision", nullable: true),
                    LastRemainingAmount = table.Column<double>(type: "double precision", nullable: true),
                    LastPumpRunningTime = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_devices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_devices_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "alarm_status_logs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    Timestamp = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    LogType = table.Column<string>(type: "text", nullable: false),
                    Code = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_alarm_status_logs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_alarm_status_logs_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "daily_frozen_logs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    FrozenAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    ReceivedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    PositiveCumulative = table.Column<double>(type: "double precision", nullable: false),
                    ReverseCumulative = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_frozen_logs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_daily_frozen_logs_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "daily_water_usages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    UsageDate = table.Column<LocalDate>(type: "date", nullable: false),
                    FirstReadingAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    LastReadingAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    InitialPositiveCumulative = table.Column<double>(type: "double precision", nullable: false),
                    FinalPositiveCumulative = table.Column<double>(type: "double precision", nullable: false),
                    InitialReverseCumulative = table.Column<double>(type: "double precision", nullable: false),
                    FinalReverseCumulative = table.Column<double>(type: "double precision", nullable: false),
                    PositiveUsage = table.Column<double>(type: "double precision", nullable: false),
                    ReverseUsage = table.Column<double>(type: "double precision", nullable: false),
                    NetUsage = table.Column<double>(type: "double precision", nullable: false),
                    SampleCount = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_water_usages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_daily_water_usages_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_alarm_snapshots",
                columns: table => new
                {
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    PumpOff = table.Column<bool>(type: "boolean", nullable: false),
                    MeterRemoved = table.Column<bool>(type: "boolean", nullable: false),
                    MagneticInterference = table.Column<bool>(type: "boolean", nullable: false),
                    RelayFault = table.Column<bool>(type: "boolean", nullable: false),
                    EmptyPipe = table.Column<bool>(type: "boolean", nullable: false),
                    ExcitationAlarm = table.Column<bool>(type: "boolean", nullable: false),
                    LowSignal = table.Column<bool>(type: "boolean", nullable: false),
                    MeasurementError = table.Column<bool>(type: "boolean", nullable: false),
                    Backflow = table.Column<bool>(type: "boolean", nullable: false),
                    AbnormallyHighFlow = table.Column<bool>(type: "boolean", nullable: false),
                    StorageError = table.Column<bool>(type: "boolean", nullable: false),
                    TrafficCollectionError = table.Column<bool>(type: "boolean", nullable: false),
                    LowBattery = table.Column<bool>(type: "boolean", nullable: false),
                    PowerLockout = table.Column<bool>(type: "boolean", nullable: false),
                    ExternalPowerConnected = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_alarm_snapshots", x => x.DeviceId);
                    table.ForeignKey(
                        name: "FK_device_alarm_snapshots_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_command_logs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    FunctionCode = table.Column<byte>(type: "smallint", nullable: false),
                    CommandId = table.Column<int>(type: "integer", nullable: false),
                    RequestPayload = table.Column<byte[]>(type: "bytea", nullable: true),
                    ResponsePayload = table.Column<byte[]>(type: "bytea", nullable: true),
                    Status = table.Column<short>(type: "smallint", nullable: false),
                    ExecutionResult = table.Column<string>(type: "text", nullable: true),
                    SequenceNumber = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    RespondedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_command_logs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_device_command_logs_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_daily_frozen_snapshots",
                columns: table => new
                {
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    FrozenAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    PositiveCumulative = table.Column<double>(type: "double precision", nullable: false),
                    ReverseCumulative = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_daily_frozen_snapshots", x => x.DeviceId);
                    table.ForeignKey(
                        name: "FK_device_daily_frozen_snapshots_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "firmware_chunk_logs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FirmwareUpgradeRequestId = table.Column<long>(type: "bigint", nullable: false),
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    SessionId = table.Column<long>(type: "bigint", nullable: false),
                    Mid = table.Column<byte>(type: "smallint", nullable: false),
                    RequestSequence = table.Column<int>(type: "integer", nullable: false),
                    Offset = table.Column<int>(type: "integer", nullable: false),
                    Length = table.Column<int>(type: "integer", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RetryCount = table.Column<int>(type: "integer", nullable: false),
                    Result = table.Column<short>(type: "smallint", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_firmware_chunk_logs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_firmware_chunk_logs_FirmwareUpgradeRequests_FirmwareUpgrade~",
                        column: x => x.FirmwareUpgradeRequestId,
                        principalTable: "FirmwareUpgradeRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_firmware_chunk_logs_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "firmware_upgrade_logs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    FirmwareVersionId = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    LastOffsetSent = table.Column<int>(type: "integer", nullable: false),
                    ErrorMessage = table.Column<string>(type: "text", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsSuccess = table.Column<bool>(type: "boolean", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: true),
                    ExecutionDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_firmware_upgrade_logs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_firmware_upgrade_logs_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_firmware_upgrade_logs_firmware_versions_FirmwareVersionId",
                        column: x => x.FirmwareVersionId,
                        principalTable: "firmware_versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "hourly_water_usages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    HourStart = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    FirstReadingAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    LastReadingAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    InitialPositiveCumulative = table.Column<double>(type: "double precision", nullable: false),
                    FinalPositiveCumulative = table.Column<double>(type: "double precision", nullable: false),
                    InitialReverseCumulative = table.Column<double>(type: "double precision", nullable: false),
                    FinalReverseCumulative = table.Column<double>(type: "double precision", nullable: false),
                    PositiveUsage = table.Column<double>(type: "double precision", nullable: false),
                    ReverseUsage = table.Column<double>(type: "double precision", nullable: false),
                    NetUsage = table.Column<double>(type: "double precision", nullable: false),
                    SampleCount = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hourly_water_usages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_hourly_water_usages_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "monthly_water_usages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    UsageYear = table.Column<int>(type: "integer", nullable: false),
                    UsageMonth = table.Column<int>(type: "integer", nullable: false),
                    FirstReadingAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    LastReadingAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    InitialPositiveCumulative = table.Column<double>(type: "double precision", nullable: false),
                    FinalPositiveCumulative = table.Column<double>(type: "double precision", nullable: false),
                    InitialReverseCumulative = table.Column<double>(type: "double precision", nullable: false),
                    FinalReverseCumulative = table.Column<double>(type: "double precision", nullable: false),
                    PositiveUsage = table.Column<double>(type: "double precision", nullable: false),
                    ReverseUsage = table.Column<double>(type: "double precision", nullable: false),
                    NetUsage = table.Column<double>(type: "double precision", nullable: false),
                    SampleCount = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_monthly_water_usages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_monthly_water_usages_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "telemetry_records",
                columns: table => new
                {
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    RecordedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    TerminalTime = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    MainVoltage = table.Column<double>(type: "double precision", nullable: false),
                    BackupVoltage = table.Column<double>(type: "double precision", nullable: false),
                    SignalStrength = table.Column<int>(type: "integer", nullable: false),
                    PositiveCumulative = table.Column<double>(type: "double precision", nullable: false),
                    ReverseCumulative = table.Column<double>(type: "double precision", nullable: false),
                    InstantaneousFlow = table.Column<double>(type: "double precision", nullable: false),
                    RemainingAmount = table.Column<double>(type: "double precision", nullable: false),
                    PumpRunningTime = table.Column<long>(type: "bigint", nullable: false),
                    RemainingAllowance = table.Column<double>(type: "double precision", nullable: false),
                    AdditionalUsage = table.Column<double>(type: "double precision", nullable: false),
                    MaxDailyTraffic = table.Column<double>(type: "double precision", nullable: false),
                    AvgDailyFlowRate = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_telemetry_records", x => new { x.DeviceId, x.RecordedAt });
                    table.ForeignKey(
                        name: "FK_telemetry_records_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "water_usage_records",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<long>(type: "bigint", nullable: false),
                    RecordObjectId = table.Column<int>(type: "integer", nullable: false),
                    RecordIndex = table.Column<int>(type: "integer", nullable: false),
                    ReceivedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    RecordTime = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    RawData = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_water_usage_records", x => x.Id);
                    table.ForeignKey(
                        name: "FK_water_usage_records_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_alarm_status_logs_DeviceId",
                table: "alarm_status_logs",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_alarm_status_logs_Timestamp",
                table: "alarm_status_logs",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_communication_logs_MeterId_Timestamp",
                table: "communication_logs",
                columns: new[] { "MeterId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_communication_logs_Timestamp",
                table: "communication_logs",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_daily_frozen_logs_DeviceId",
                table: "daily_frozen_logs",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_daily_frozen_logs_FrozenAt",
                table: "daily_frozen_logs",
                column: "FrozenAt");

            migrationBuilder.CreateIndex(
                name: "IX_daily_water_usages_DeviceId_UsageDate",
                table: "daily_water_usages",
                columns: new[] { "DeviceId", "UsageDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_device_command_logs_DeviceId",
                table: "device_command_logs",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_devices_SerialNumber",
                table: "devices",
                column: "SerialNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_devices_TenantId",
                table: "devices",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_firmware_chunk_logs_DeviceId",
                table: "firmware_chunk_logs",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_firmware_chunk_logs_FirmwareUpgradeRequestId_Offset",
                table: "firmware_chunk_logs",
                columns: new[] { "FirmwareUpgradeRequestId", "Offset" });

            migrationBuilder.CreateIndex(
                name: "IX_firmware_upgrade_logs_DeviceId",
                table: "firmware_upgrade_logs",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_firmware_upgrade_logs_FirmwareVersionId",
                table: "firmware_upgrade_logs",
                column: "FirmwareVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_hourly_water_usages_DeviceId_HourStart",
                table: "hourly_water_usages",
                columns: new[] { "DeviceId", "HourStart" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_monthly_water_usages_DeviceId_UsageYear_UsageMonth",
                table: "monthly_water_usages",
                columns: new[] { "DeviceId", "UsageYear", "UsageMonth" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_system_event_logs_Category_Level_Timestamp",
                table: "system_event_logs",
                columns: new[] { "Category", "Level", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_system_event_logs_Timestamp",
                table: "system_event_logs",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_telemetry_records_RecordedAt",
                table: "telemetry_records",
                column: "RecordedAt");

            migrationBuilder.CreateIndex(
                name: "IX_water_usage_records_DeviceId_RecordObjectId_RecordTime",
                table: "water_usage_records",
                columns: new[] { "DeviceId", "RecordObjectId", "RecordTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "alarm_status_logs");

            migrationBuilder.DropTable(
                name: "communication_logs");

            migrationBuilder.DropTable(
                name: "daily_frozen_logs");

            migrationBuilder.DropTable(
                name: "daily_water_usages");

            migrationBuilder.DropTable(
                name: "device_alarm_snapshots");

            migrationBuilder.DropTable(
                name: "device_command_logs");

            migrationBuilder.DropTable(
                name: "device_daily_frozen_snapshots");

            migrationBuilder.DropTable(
                name: "firmware_chunk_logs");

            migrationBuilder.DropTable(
                name: "firmware_upgrade_logs");

            migrationBuilder.DropTable(
                name: "hourly_water_usages");

            migrationBuilder.DropTable(
                name: "monthly_water_usages");

            migrationBuilder.DropTable(
                name: "system_event_logs");

            migrationBuilder.DropTable(
                name: "telemetry_records");

            migrationBuilder.DropTable(
                name: "water_usage_records");

            migrationBuilder.DropTable(
                name: "FirmwareUpgradeRequests");

            migrationBuilder.DropTable(
                name: "firmware_versions");

            migrationBuilder.DropTable(
                name: "devices");

            migrationBuilder.DropTable(
                name: "Tenants");
        }
    }
}
