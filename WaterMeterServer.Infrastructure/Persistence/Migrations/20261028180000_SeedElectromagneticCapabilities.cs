using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WaterMeterServer.Infrastructure.Persistence;

#nullable disable

namespace WaterMeterServer.Infrastructure.Persistence.Migrations;

[DbContext(typeof(WaterMeterDbContext))]
[Migration("20261028180000_SeedElectromagneticCapabilities")]
public sealed class SeedElectromagneticCapabilities : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            INSERT INTO device_model_capabilities ("DeviceModelId", "Code") VALUES
            (1, 'command.read.0x70F2'),
            (1, 'command.read.0xB070'),
            (1, 'command.read.0xB05C'),
            (1, 'command.read.0x70EE'),
            (1, 'command.read.0x0002'),
            (1, 'command.read.0xB055'),
            (1, 'command.read.0x70DA'),
            (1, 'command.read.0x70B6'),
            (1, 'command.read.0xB061'),
            (1, 'command.read.0x70C0'),
            (1, 'command.read.0x200E'),
            (1, 'command.read.0x0016'),
            (1, 'command.read.0xA013'),
            (1, 'command.read.0x200A'),
            (1, 'command.read.0x2012'),
            (1, 'command.read.0x2007'),
            (1, 'command.read.0x70F4'),
            (1, 'command.read.0x70F5'),
            (1, 'command.write.0x0002'),
            (1, 'command.write.0x0067'),
            (1, 'command.write.0xB055'),
            (1, 'command.write.0x70DA'),
            (1, 'command.write.0x70B6'),
            (1, 'command.write.0xB061'),
            (1, 'command.write.0x70C0'),
            (1, 'command.write.0x200E'),
            (1, 'command.write.0x2012'),
            (1, 'command.write.0x2007'),
            (1, 'command.record.0xB06B'),
            (1, 'command.record.0xB033'),
            (1, 'command.record.0xB034'),
            (1, 'command.record.0xB035'),
            (1, 'command.record.0xB036');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM device_model_capabilities
            WHERE "DeviceModelId" = 1 AND "Code" IN (
                'command.read.0x70F2', 'command.read.0xB070', 'command.read.0xB05C',
                'command.read.0x70EE', 'command.read.0x0002', 'command.read.0xB055',
                'command.read.0x70DA', 'command.read.0x70B6', 'command.read.0xB061',
                'command.read.0x70C0', 'command.read.0x200E', 'command.read.0x0016',
                'command.read.0xA013', 'command.read.0x200A', 'command.read.0x2012',
                'command.read.0x2007', 'command.read.0x70F4', 'command.read.0x70F5',
                'command.write.0x0002', 'command.write.0x0067', 'command.write.0xB055',
                'command.write.0x70DA', 'command.write.0x70B6', 'command.write.0xB061',
                'command.write.0x70C0', 'command.write.0x200E', 'command.write.0x2012',
                'command.write.0x2007', 'command.record.0xB06B', 'command.record.0xB033',
                'command.record.0xB034', 'command.record.0xB035', 'command.record.0xB036'
            );
            """);
    }
}
