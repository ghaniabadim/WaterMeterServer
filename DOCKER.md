# اجرای WaterMeterServer با Docker

## راه‌اندازی

```bash
cp .env.example .env
# مقادیر secrets را در .env تنظیم کنید
docker compose up -d --build
docker compose logs -f water-meter-server
```

سرویس TCP روی پورت `502` و API روی پورت `5080` در دسترس هستند. مقدار
`API_KEY` باید در هدر درخواست‌های API با نام `X-Api-Key` ارسال شود.

```bash
curl -H "X-Api-Key: YOUR_API_KEY" http://localhost:5080/api/meters
```

## فایل‌های Firmware

فایل‌های Firmware در volume دائمی `firmware-data` نگهداری می‌شوند. مسیر فایل
در رکورد `FirmwareUpgradeRequest` باید مسیر داخل کانتینر باشد:

```text
/var/lib/water-meter/firmware/my-firmware.bin
```

برای کپی فایل به volume:

```bash
docker compose cp ./my-firmware.bin water-meter-server:/var/lib/water-meter/firmware/
```

## توقف و پشتیبان‌گیری

```bash
docker compose down
docker compose exec postgres pg_dump -U watermeter watermeter > watermeter-backup.sql
```

برای حذف داده‌های دیتابیس و Firmware، باید به‌صورت صریح volumeها را حذف کنید:

```bash
docker compose down -v
```

## آزمون PostgreSQL ایزوله

این Compose از دیتابیس استقرار جداست و فقط پورت `127.0.0.1:55432` و volume اختصاصی تست را استفاده می‌کند. آزمون integration به همین اتصال ثابت متصل است:

```bash
docker compose -p aria-sanjesh-mdm-test -f docker-compose.test.yml up -d --wait
dotnet test WaterMeterServer.Infrastructure.Tests/WaterMeterServer.Infrastructure.Tests.csproj
docker compose -p aria-sanjesh-mdm-test -f docker-compose.test.yml down
```

برای reset کامل فقط volume تست:

```bash
docker compose -p aria-sanjesh-mdm-test -f docker-compose.test.yml down -v
```

در محیط استقرار `Database:ApplyMigrationsOnStartup` به‌طور پیش‌فرض خاموش است. migration اولیه فقط روی دیتابیس خالی آزمایش شده است؛ روی دیتابیسی که جدول دارد، تا زمان baseline و تطبیق schema فعالش نکنید.
