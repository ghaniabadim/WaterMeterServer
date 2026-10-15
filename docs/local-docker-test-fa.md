# محیط آزمون محلی Docker

این Compose برای اجرای یک نمونهٔ جداگانه از WorkerService و آزمون‌های پروتکل و PostgreSQL روی همان میزبان است. هیچ تنظیم اتصال به VPS یا پایگاه‌دادهٔ عملیاتی در آن وجود ندارد.

## اجرا

از ریشهٔ مخزن:

```sh
docker compose -p aria-sanjesh-mdm-test -f docker-compose.test.yml up --build --abort-on-container-exit --exit-code-from test-runner
```

برای خاموش‌کردن سرویس‌ها پس از اجرا:

```sh
docker compose -p aria-sanjesh-mdm-test -f docker-compose.test.yml down
```

دادهٔ PostgreSQL و spool آزمایشی در volumeهای نام‌دار باقی می‌مانند. برای پاک‌کردن داده‌ها، پس از اطمینان از اینکه دادهٔ محلی لازم نیست، می‌توان volumeهای همین پروژهٔ Compose را جداگانه حذف کرد.

## سرویس‌ها و پورت‌ها

- `postgres-test`: PostgreSQL 17 با دیتابیس و گذرواژهٔ صرفاً آزمایشی؛ روی `127.0.0.1:55432` در دسترس است.
- `worker-test`: یک WorkerService جدا؛ API روی `127.0.0.1:25080` و TCP کنتور روی `127.0.0.1:25502` منتشر می‌شود.
- `test-runner`: پس از سالم‌شدن WorkerService، آزمون‌های Protocol، Infrastructure و API-to-TCP E2E را اجرا می‌کند و نتیجهٔ ناموفق را به Compose برمی‌گرداند.

تمام گذرواژه‌ها، کلید AES و API key داخل Compose مقادیر ثابت آزمایشی هستند و نباید در محیط عملیاتی استفاده شوند. پورت‌ها فقط به loopback میزبان bind شده‌اند. login آزمون با نقش `TenantOperator` و API key با نقش `TenantReader`، هر دو برای `e2e-tenant` تنظیم شده‌اند؛ آزمون E2E این tenant و tenant جداگانهٔ fixture را در دیتابیس ایزوله می‌سازد.

برای اجرای simulator اختیاری، ابتدا WorkerService را با همین Compose بالا بیاورید و یک meter با شناسهٔ `000000000001` و یک فرمان read برای `70DA` در دیتابیس تست آماده کنید؛ سپس سرویس `terminal-simulator` را با profile `simulator` اجرا کنید. این سرویس فقط به WorkerService و PostgreSQL همین Compose متصل می‌شود.

آزمون E2E پیش از اتصال، connection string، آدرس/پورت API و TCP، کلید AES، credential و مسیر firmware را با allowlist آزمایشی تطبیق می‌دهد. مسیر نسخه‌دار `/api/v1` برای login و GET آزموده می‌شود؛ درخواست‌های بدون توکن به مسیرهای versioned و compatibility باید 401 بگیرند. API key نقش Reader برای GET=200 و ثبت فرمان/آپلود firmware=403 بررسی می‌شود. endpoint فرمان با idempotency مفقود باید 400 بدهد، ثبت معتبر 202 و استفادهٔ دوباره از کلید با محتوای متفاوت 409. login اپراتور، دریافت فرمان از اتصال TCP کنتور، قطع اتصال پس از دریافت کامل فریم، reconnect با terminal simulator، پاسخ read و tracking نهایی `Succeeded` را بررسی می‌کند. `SentAt` برای همان fixture دیتابیس تست منقضی می‌شود تا تست منتظر فاصلهٔ retry سی‌ثانیه‌ای نماند. آپلود multipart با ورودی path traversal بررسی می‌شود؛ فایل باید زیر مسیر firmware بماند و در cleanup تست حذف شود. همچنین فهرست کنتورها را به tenant خودی محدود می‌کند و جزئیات/فهرست فرمان و ثبت فرمان برای کنتور tenant دیگر را با 404 می‌بندد. سناریوی E2E دوم پنج بایت از قاب فرمان را روی TCP واقعی می‌نویسد و بعد خطا می‌دهد؛ attempt باید `WriteFailedUnknown` و فرمان `Pending` بماند. آخرین اجرای کامل Compose موفق بود: protocol **۱۲۳/۱۲۳**، infrastructure **۱۳/۱۳** و E2E **۲/۲**.

## آزمون بار ۵۰۰۰ کنتور

آزمون بار فقط با Compose و volumeهای مستقل اجرا می‌شود؛ Compose نام سرویس، پروژه، شبکه و volumeهای `aria-sanjesh-mdm-load-*` و پورت‌های loopback جدا دارد. اتصال database و AES test-only را در کد آزمون allowlist می‌کند. برای اجرا:

```sh
./scripts/run-docker-load-test.sh
```

این wrapper فقط کانتینرها و volumeهای disposable با پیشوند `aria-sanjesh-mdm-load-*` را پیش از اجرا پاک می‌کند تا اجرای ناموفق قبلی، spool و tenantهای stale را به اجرای تازه منتقل نکند. volumeهای Compose عادی و هر سرویس دیگر خارج از پروژهٔ load دست‌نخورده می‌مانند. فایل overlay برای جایگزینی فهرست پورت‌ها از `!override` استفاده می‌کند و به Docker Compose نسخهٔ ۲٫۲۴٫۴ یا جدیدتر نیاز دارد.

runner، ۵۰۰۰ کنتور مصنوعی را ثبت می‌کند، حداکثر ۴۰ handshake را هم‌زمان انجام می‌دهد و ۵۰۰۰ TCP session تأییدشده را پیش از ارسال اولیه باز نگه می‌دارد. چون Worker بعد از تکمیل چرخهٔ گزارش اتصال را می‌بندد، ارسال‌های دوره‌ای با handshake/reconnect تازه انجام می‌شوند. پس از موج اولیه، cohortهای ۱۰۰۰، ۱۵۰۰ و ۲۵۰۰ کنتوری cadence هدف ۵، ۱۰ و ۲۰ ثانیه دارند؛ این profile صرفاً فرض آزمایش است. آخرین اجرای موفق ۱۵ اکتبر ۲۰۲۶، ۱۴۵۰۰ گزارش را با **۱۰۷٫۸ گزارش/ثانیه ارسال** و **۸۵٫۹ گزارش/ثانیه persist** کرد؛ reconnectها **۱۳۲٫۵/s** بودند، اما زمان واقعی schedule به **۷۱٫۷s** رسید در برابر هدف ۲۰s. چرخهٔ گزارش تا End Frame p50 **۱۲۸۶٫۵ms** و p95 **۱۶۱۶٫۳ms**، ingest تقریبی p50 **۵۲۷٫۶ms** و p95 **۹۴۵٫۷ms**، drain **۳۴٫۲۳s**، peak اتصال PostgreSQL **۴۵/۳۰۰** و peak spool **۹۵۱۴** بود؛ خطا صفر بود. snapshot منابع حین اجرا (نه peak) Worker **۷۵٫۲۴٪ CPU/۱۶۹٫۲MiB**، PostgreSQL **۱۲۸٫۲۴٪/۱۷۷٫۷MiB** و runner **۲۶٫۵۳٪/۵۲۳٫۶MiB** بود. load Compose فقط در تست سقف PostgreSQL را ۳۰۰ می‌کند. cadence هدف محقق نشد؛ اجرای طولانی، نقطهٔ اشباع و اندازه‌گیری peak منابع/pool هنوز باز است.
