# راهنمای انتشار نسخهٔ API روی VPS با Docker

این راهنما روند پیشنهادی ساخت، انتقال، استقرار و بازگشت نسخهٔ API را توضیح می‌دهد. آن را فقط پس از تأیید مسیر اجرای واقعی سرویس روی VPS (Compose یا systemd)، پوشهٔ کاری مرجع، و محل مستقل backup اجرا کنید.

## وضعیت و پیش‌نیازهای محیط

- مقصد محیط تست که پیش‌تر استفاده شده: `185.231.115.240` با SSH روی پورت `2222`.
- پورت‌های میزبان محیط تست: `25080` برای HTTP API و `25502` برای TCP کنتورها.
- PostgreSQL تست پیش‌تر روی پورت میزبان `55432` دیده شده است.
- این اطلاعات، مسیر authoritative اجرای سرویس را مشخص نمی‌کند. پیش از استقرار، نام Compose project، مسیر فایل Compose، نام سرویس، تنظیم reverse proxy و روش rollback فعلی را روی VPS احراز کنید.
- فایل [`docker-compose.server.yml`](../docker-compose.server.yml) الگوی استقرار مخزن است؛ به دیتابیس بیرونی متصل می‌شود، migration را به‌طور پیش‌فرض خودکار اجرا نمی‌کند، API را روی `127.0.0.1:5080` می‌بندد و TCP را روی `502` گوش می‌دهد.
- فایل تنظیمات مانند `.env.server` محرمانه است؛ آن را در Git، image، log یا خروجی ترمینال قرار ندهید.

## ۱. انتخاب و آزمون نسخه

ابتدا مطمئن شوید نسخهٔ موردنظر دقیقاً مشخص است و تغییرات ناخواسته وارد انتشار نمی‌شوند:

```bash
git status --short
git diff --stat
git log -5 --oneline
```

فقط پس از مرور تغییرات و انتخاب commit انتشار، تست‌ها و build را اجرا کنید:

```bash
dotnet test WaterMeterServer.slnx -c Release
dotnet publish WaterMeterServer.WorkerService/WorkerService.csproj \
  -c Release -o ./artifacts/publish
```

اگر نسخهٔ انتشار همان commit فعلی است، image را با tag یکتا بسازید و برای انتقال archive کنید:

```bash
VERSION="$(git rev-parse --short HEAD)"
docker build -t "water-meter-server:$VERSION" .
docker save "water-meter-server:$VERSION" | gzip > "water-meter-server-$VERSION.tar.gz"
sha256sum "water-meter-server-$VERSION.tar.gz"
```

اگر فایل‌های تغییرکرده یا untracked در checkout هستند، ابتدا مشخص کنید کدام‌یک باید در نسخه باشند؛ انتشار کل working tree بدون این بررسی توصیه نمی‌شود.

## ۲. پشتیبان‌گیری و آماده‌سازی rollback

پیش از جایگزینی نسخه:

1. از PostgreSQL مقصد با `pg_dump` پشتیبان بگیرید و وجود و اندازهٔ فایل را بررسی کنید.
2. از volumeهای telemetry spool و firmware هم پشتیبان بگیرید.
3. backup را در مقصدی مستقل از دیسک دادهٔ اصلی نگه دارید و restore آن را در محیط جداگانه آزمایش کنید.
4. tag/image قبلی، تنظیمات اجرای فعلی و فرمان بازگردانی را ثبت کنید.
5. migrationهای نسخه را بررسی کنید. در Compose سرور، `Database__ApplyMigrationsOnStartup` پیش‌فرض `false` است؛ آن را بدون تطبیق schema واقعی و تأیید backup فعال نکنید.

برای backup سازگار از spool، سرویس را در بازهٔ نگهداری متوقف کنید؛ توقف می‌تواند دریافت TCP کنتورها را نیز موقتاً متوقف کند. روی VPS قبلاً `/opt/backups` روی همان filesystem دادهٔ Docker دیده شده است؛ آن مسیر به‌تنهایی backup مستقل محسوب نمی‌شود.

**هشدار:** `docker compose down -v` volumeها را حذف می‌کند. برای استقرار و rollback از این فرمان استفاده نکنید.

## ۳. اعتبارسنجی تنظیمات Compose

اگر پس از بررسی مشخص شد Compose فایل مرجع همان `docker-compose.server.yml` است، ابتدا تنظیمات نهایی را بدون چاپ secrets بازبینی کنید. فایل باید روی VPS و در پوشهٔ کاری موردتأیید وجود داشته باشد:

```bash
docker compose -f docker-compose.server.yml --env-file .env.server config -q
```

فایل Compose از متغیرهایی مانند `CONNECTION_STRING`، `PROTOCOL_AES_KEY`، `API_KEY`، `AUTH_INITIAL_USERNAME`، `AUTH_INITIAL_PASSWORD` و `API_ALLOWED_ORIGINS` استفاده می‌کند. مقدار واقعی آن‌ها را در چت یا log وارد نکنید.

## ۴. انتقال و بارگذاری image روی VPS

از سیستم توسعه، archive را به VPS منتقل کنید:

```bash
scp -P 2222 "water-meter-server-$VERSION.tar.gz" \
  root@185.231.115.240:/tmp/
```

روی VPS checksum را با مقدار ثبت‌شده در مرحلهٔ ساخت مقایسه و سپس image را بارگذاری کنید:

```bash
sha256sum "/tmp/water-meter-server-$VERSION.tar.gz"
gzip -dc "/tmp/water-meter-server-$VERSION.tar.gz" | docker load
docker image inspect "water-meter-server:$VERSION"
```

مقدار SHA-256 روی VPS باید دقیقاً با مقدار سیستم توسعه برابر باشد. از tag یکتا استفاده کنید؛ tagهایی مانند `latest` نسخهٔ قبلی را برای rollback مبهم می‌کنند.

## ۵. استقرار

پس از backup موفق، تأیید migration و احراز مسیر Compose، tag سرویس را روی نسخهٔ جدید تنظیم کنید. سپس پیکربندی را validate و سرویس را جایگزین کنید:

```bash
docker compose -f docker-compose.server.yml --env-file .env.server config -q
docker compose -f docker-compose.server.yml --env-file .env.server up -d
```

این فرمان‌ها فقط برای حالتی هستند که همین Compose واقعاً مالک سرویس VPS باشد. اگر سرویس با systemd یا Compose دیگری اجرا می‌شود، از روی این فایل سرویس موازی نسازید؛ فرمان‌ها را با runbook مالک سرویس تطبیق دهید.

## ۶. بررسی پس از استقرار

نام کانتینر واقعی را از `docker ps` پیدا کنید، سپس logهای اخیر را مرور کنید:

```bash
docker ps
docker logs --tail 200 <container-name>
```

اگر API روی loopback پورت `5080` تنظیم شده است، از خود VPS این بررسی‌ها را اجرا کنید:

```bash
curl -i --max-time 10 http://127.0.0.1:5080/healthz
curl -i --max-time 10 http://127.0.0.1:5080/readyz
```

`/healthz` زنده بودن فرایند HTTP و `/readyz` دسترسی به PostgreSQL را بررسی می‌کند. سپس درخواست API احراز هویت‌شده، اتصال TCP آزمایشی، ثبت و بازیابی telemetry، و دسترسی reverse proxy را نیز بررسی کنید. پاسخ موفق health به‌تنهایی صحت جریان کامل کنتورها را ثابت نمی‌کند.

برای محیط تستی که پورت میزبان آن `25080` است، آزمون بیرونی endpoint را با آدرس `http://185.231.115.240:25080` انجام دهید. پورت TCP تست `25502` است. این پورت‌ها را با تنظیمات Compose سرور (`5080` و `502`) اشتباه نگیرید.

## ۷. rollback

اگر health check، اتصال DB یا آزمون API/TCP شکست خورد:

1. ثبت درخواست‌های جدید را طبق رویهٔ سرویس متوقف کنید.
2. tag قبلی image را در Compose یا تنظیم اجرای واقعی برگردانید.
3. سرویس را با همان روش مالک اصلی restart کنید.
4. `/healthz`، `/readyz`، API و TCP را دوباره بررسی کنید.
5. اگر migration ناسازگار اجرا شده، rollback برنامه به‌تنهایی کافی نیست؛ restore دیتابیس را فقط طبق رویهٔ backup و روی مقصد تأییدشده انجام دهید.

از حذف یا بازسازی volumeها برای rollback استفاده نکنید. قبل از هر restore، مقصد و نسخهٔ backup را دقیقاً کنترل کنید تا دادهٔ محیط دیگری بازنویسی نشود.

## محدودیت‌های تأییدشده

این فایل یک runbook پیشنهادی بر مبنای فایل‌های مخزن است. مسیر authoritative سرویس فعلی VPS، محل backup مستقل و restore عملیاتی دیتابیس و spool هنوز باید توسط مالک سرویس تأیید شوند. تا آن زمان، دستورهای این راهنما را به‌عنوان مجوز اجرای استقرار روی محیط عملیاتی تلقی نکنید.

## وضعیت پیش‌پرواز انتشار: ۱۶ دسامبر ۲۰۲۶

نتیجهٔ پیش‌پرواز فقط‌خواندنی در تسک میزیتو `6b229aba56c522b45ca25e89` ثبت شده است. در این بررسی image منتقل نشد، کانتینر تغییر نکرد و migration اجرا نشد.

- شاخهٔ تغییرات محلی `fix/periodic-reporting-260803` است و تغییرات هنوز commit نشده‌اند؛ بنابراین artifact انتشار شناسهٔ immutable ندارد.
- کانتینر فعال به فایل Compose یا راه‌انداز authoritative مشخصی وصل نشده است. وجود فایل Compose در مخزن، مالکیت آن بر کانتینر فعال را ثابت نمی‌کند.
- VPS دیسک دادهٔ جداگانه ندارد و `/opt/backups` روی همان دیسک دادهٔ اصلی است؛ پس مقصد مستقل backup در دسترس نیست.
- تاریخچهٔ migration دیتابیس تست تا `20261210090000_BackfillUsageFromPeriodicTelemetry` است. migration `20261216120000_AddCurrentPeriodAllowedVolumeTelemetry` هنوز اجرا نشده است.

در نتیجه، پیش از هر انتشار باید مالک سرویس مسیر اجرای authoritative و مقصد مستقل backup را مشخص کند؛ سپس restore هماهنگ DB و spool در محیط جداگانه اثبات و سازگاری migration با schema موجود بررسی شود. گزارش آزمون و جزئیات پیش‌پرواز در [`periodic-reporting-260803-validation-fa.md`](periodic-reporting-260803-validation-fa.md) ثبت شده است.
