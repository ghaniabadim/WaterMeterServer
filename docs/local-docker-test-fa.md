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

آزمون E2E پیش از اتصال، connection string، آدرس/پورت API و TCP، کلید AES، credential و مسیر firmware را با allowlist آزمایشی تطبیق می‌دهد. مسیر نسخه‌دار `/api/v1` برای login و GET آزموده می‌شود؛ درخواست‌های بدون توکن به مسیرهای versioned و compatibility باید 401 بگیرند. API key نقش Reader برای GET=200 و ثبت فرمان/آپلود firmware=403 بررسی می‌شود. endpoint فرمان با idempotency مفقود باید 400 بدهد، ثبت معتبر 202 و استفادهٔ دوباره از کلید با محتوای متفاوت 409. login اپراتور، دریافت فرمان از اتصال TCP کنتور، قطع اتصال پس از دریافت کامل فریم، reconnect با terminal simulator، پاسخ read و tracking نهایی `Succeeded` را بررسی می‌کند. `SentAt` برای همان fixture دیتابیس تست منقضی می‌شود تا تست منتظر فاصلهٔ retry سی‌ثانیه‌ای نماند. آپلود multipart با ورودی path traversal بررسی می‌شود؛ فایل باید زیر مسیر firmware بماند و در cleanup تست حذف شود. همچنین فهرست کنتورها را به tenant خودی محدود می‌کند و جزئیات/فهرست فرمان و ثبت فرمان برای کنتور tenant دیگر را با 404 می‌بندد. سناریوی E2E دوم پنج بایت از قاب فرمان را روی TCP واقعی می‌نویسد و بعد خطا می‌دهد؛ attempt باید `WriteFailedUnknown` و فرمان `Pending` بماند. آخرین اجرای کامل Compose موفق بود: protocol **۱۲۲/۱۲۲**، infrastructure **۱۳/۱۳** و E2E **۲/۲**.

## آزمون بار ۵۰۰۰ کنتور

آزمون بار فقط با Compose و volumeهای مستقل اجرا می‌شود؛ Compose نام سرویس، پروژه، شبکه و volumeهای `aria-sanjesh-mdm-load-*` و پورت‌های loopback جدا دارد. اتصال database و AES test-only را در کد آزمون allowlist می‌کند. برای اجرا:

```sh
docker compose -p aria-sanjesh-mdm-load \
  -f docker-compose.test.yml -f docker-compose.load.yml \
  up --build --abort-on-container-exit --exit-code-from test-runner
```

runner، ۵۰۰۰ meter مصنوعی را ثبت می‌کند، حداکثر ۴۰ handshake را هم‌زمان انجام می‌دهد، ۵۰۰۰ TCP session را باز نگه می‌دارد، از هر کنتور یک گزارش 70F2 می‌فرستد و تا persist شدن همهٔ گزارش‌ها در PostgreSQL صبر می‌کند. آخرین اجرای ۱۵ اکتبر ۲۰۲۶، **۱/۱ موفق** شد و این خروجی را داد: `peak_connections=5000`، `handshakes_per_second=378.9`، handshake latency برابر p50 **۹۵٫۶ms** و p95 **۱۶۴٫۵ms**، `reports_sent_per_second=112.4`، `reports_persisted_per_second=112.7`، ingest latency تقریبی p50 **۸۸۹٫۱ms** و p95 **۹۷۱٫۴ms**، `persistence_seconds=44.37`، `peak_db_connections=42` از سقف ۱۰۰، `peak_spool_queue=4985` و `error_rate=0`. ارسال گزارش روی socket سریع بود (p95=۰٫۱ms)؛ زمان ingest با دقت ثانیه‌ای ساعت BCD کنتور محاسبه می‌شود و تقریب است. PostgreSQL تست با سقف پیش‌فرض ۱۰۰ client، وقتی ۲۰۰ handshake موازی بود، خطای `53300: too many clients already` داد؛ throttle روی ۴۰ اتصال، آزمون را با فضای اتصال برای workerها موفق کرد. سناریو یک موج هم‌زمان را می‌سنجد؛ نرخ‌های دوره‌ای متفاوت، CPU/RAM و نقطهٔ اشباع در بار پایدار هنوز اندازه‌گیری نشده‌اند.
