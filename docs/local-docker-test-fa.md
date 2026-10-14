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
- `test-runner`: پس از سالم‌شدن WorkerService، آزمون‌های Protocol و Infrastructure را اجرا می‌کند و نتیجهٔ ناموفق را به Compose برمی‌گرداند.

تمام گذرواژه‌ها، کلید AES و API key داخل Compose مقادیر ثابت آزمایشی هستند و نباید در محیط عملیاتی استفاده شوند. پورت‌ها فقط به loopback میزبان bind شده‌اند. Health check سرویس از مسیر HTTP داخلی `/healthz` استفاده می‌کند.
