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

## پشتیبان‌گیری و توقف محیط محلی

```bash
docker compose up -d --wait
docker compose exec -T postgres sh -c 'pg_dump -U "$POSTGRES_USER" "$POSTGRES_DB"' > watermeter-local-backup.sql
test -s watermeter-local-backup.sql
docker compose down
```

این dump فقط PostgreSQL را پوشش می‌دهد؛ Firmware و telemetry spool در volumeهای جدا هستند. restore را فقط به یک PostgreSQL تازه و خالی که مختص restore آزمایشی است انجام دهید؛ دستور زیر روی دیتابیس Compose موجود، اگر دارای جدول باشد، اجرا نشود. پیش از restore از معتبر و مورداعتماد بودن dump مطمئن شوید:

```bash
docker compose up -d --wait
docker compose exec -T postgres sh -c 'psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" "$POSTGRES_DB"' < watermeter-local-backup.sql
```

`docker compose down -v` حجم‌های PostgreSQL، firmware و spool را حذف می‌کند. از آن برای Compose عادی یا محیط استقرار استفاده نکنید؛ فقط پروژهٔ تستی با volumeهای disposable را reset کنید.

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

در Compose عادی/سرور `Database:ApplyMigrationsOnStartup` به‌طور پیش‌فرض خاموش است؛ Compose تست آن را روشن می‌کند. برنامه در صورت فعال بودن migrationهای EF را با `MigrateAsync` اجرا می‌کند. migration اولیه روی DB خالی آزمایش شده است؛ upgrade از schema legacy عملیاتی هنوز ثابت نشده و تا زمان baseline و تطبیق schema گزینه را برای DB دارای جدول فعال نکنید. جزئیات migration، backup، امنیت و موارد باز در `docs/operations-readiness-fa.md` آمده است.
