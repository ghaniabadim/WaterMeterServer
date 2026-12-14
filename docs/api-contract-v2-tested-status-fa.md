# قرارداد API فعلی و وضعیت آزمون‌ها

**تاریخ بررسی:** ۵ دسامبر ۲۰۲۶  
**مبنای این سند:** سورس محلی همین checkout؛ وضعیت استقرار VPS در این بررسی تأیید نشده است.

## فایل‌های مرجع برای تیم فرانت

- [`openapi-v2.yaml`](openapi-v2.yaml) قرارداد ماشین‌خوان OpenAPI 3.0.3 و مرجع مسیرها، ورودی‌ها، پاسخ‌ها و schemaهاست. این فایل ۵۸ مسیر دارد.
- [`frontend-api-contract-fa.md`](frontend-api-contract-fa.md) راهنمای فارسی اتصال فرانت، احراز هویت، scope، فیلترها و رفتارهای API است.

کلاینت جدید باید از `/api/v2` استفاده کند. مسیرهای `/api/v1` و `/api` برای سازگاری در کد نگه‌داری شده‌اند. مسیرهای سلامت `GET /healthz` و `GET /readyz` عمومی هستند. نشانی محلی API از تنظیمات فعلی `http://localhost:5080` است؛ نشانی VPS یا نسخهٔ فعال آن در این سند تضمین نمی‌شود.

## منابع API ثبت‌شده در کد

مسیرهای V2 در `WaterMeterServer.WebApi` گروه‌بندی شده‌اند:

| منبع | مسیرهای اصلی |
|---|---|
| احراز هویت و کاربران | `/auth/login`, `/auth/register`, `/auth/logout`, `/auth/me`, `/auth/profile`, `/auth/password`, `/users/me`, `/users`, `/users/summary`, `/users/{id}` و مسیرهای review، restore و password |
| نقش‌ها و سازمان‌ها | `/roles`, `/roles/{id}`, `/permissions`, `/tenants`, `/tenants/{id}` |
| مناطق بهره‌برداری | `/operating-units`, `/operating-units/summary`, `/operating-units/{id}` و restore |
| استان و شهرستان | `/locations/provinces`, `/locations/provinces/{provinceCode}/counties` |
| مشترکین | `/subscribers`, `/subscribers/summary`, `/subscribers/{id}` و مسیرهای restore و subscriptions |
| کنتورها | `/meters`, `/meters/summary`, `/meters/{serialNumber}` و مسیرهای restore و assignment؛ کاتالوگ‌های `/meter-models` و `/communication-modules` |
| پایش و داده | `/dashboard`, `/dashboard/map`, `/alerts`, و مسیرهای meter برای `monitoring`, `telemetry`, `usage`, `alarms`, `events` و `operations` |
| فرمان و firmware | مسیرهای meter برای `requests`, `settings`, `commands`, `firmware` و مسیرهای `/requests/{id}` و `/firmware/{id}` |
| ممیزی | `/audit/events` |

برای روش احراز هویت، نام دقیق فیلدها، queryها، schema پاسخ‌ها، کدهای خطا و مجوزها، فایل OpenAPI مرجع است؛ این جدول خلاصهٔ موجودی routeهاست و جایگزین schema نیست.

## شواهد آزمون

- `docs/openapi-v2.yaml`، `docs/openapi-v1.yaml` و `docs/openapi.yaml` با parser YAML بررسی شدند؛ هر سه معتبرند و ارجاع‌های داخلی `$ref` آن‌ها resolve می‌شوند.
- آزمون‌های `WaterMeterServer.WebApi.Tests` در این محیط اجرا شدند: **۶ موفق، صفر ناموفق**. این‌ها آزمون‌های middleware دسترسی metrics و زمینهٔ audit هستند؛ به‌تنهایی آزمون یکپارچهٔ همهٔ endpointها محسوب نمی‌شوند.
- در سورس آزمون‌های endpoint/E2E برای کاتالوگ استان و شهرستان، مدیریت کنتور، جست‌وجوی مشترک با سریال کنتور، scope مشترکین و واحدها، نقش‌ها، Tenantها، scope مدیریت کاربران و چرخهٔ فرمان TCP وجود دارد.
- آزمون E2E این نوبت اجرا نشد: محیط آن به test worker و پایگاه دادهٔ ایزولهٔ تعریف‌شده در `docker-compose.test.yml` نیاز دارد و دسترسی Docker در این نشست موجود نبود. آزمون بار ۵۰۰۰ کنتوری نیز opt-in است و اجرا نشده است.

## محدودهٔ اعتبار

این سند می‌گوید قرارداد در سورس محلی چیست و چه شواهد آزمونی در مخزن موجود است. اجرای موفق آزمون‌های واحد بالا، موفقیت همهٔ endpointها، اتصال فرانت به آن‌ها، یا فعال‌بودن همین نسخه روی VPS را اثبات نمی‌کند. پیش از انتشار، آزمون E2E روی محیط تست ایزوله و تطبیق image مستقر با همین checkout لازم است.
