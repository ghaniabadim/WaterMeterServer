# راهنمای API سامانه MDM

این پوشه Wiki قابل مرور APIهای پیاده‌سازی‌شده در `WaterMeterServer.WorkerService` است. فهرست مسیرها از نگاشت‌های endpoint در کد استخراج شده و برای قرارداد جزئی درخواست/پاسخ باید به فایل OpenAPI همان نسخه رجوع کرد.

## شروع سریع

- [اصول مشترک، احراز هویت و پاسخ خطا](01-اصول-مشترک.md)
- [فهرست endpointها](02-فهرست-endpointها.md)
- [فهرست سراسری هشدارها](03-هشدارهای-سراسری.md)
- [قرارداد OpenAPI v2](../openapi-v2.yaml)
- [قرارداد OpenAPI v1](../openapi-v1.yaml)
- [قرارداد alias بدون نسخه](../openapi.yaml)
- [وضعیت تطبیق فرانت‌اند و بک‌اند](../api-front-alignment-status-fa.md)

## دامنه‌ها

| دامنه | مسیرهای اصلی |
|---|---|
| ورود و کاربران | `/auth`, `/users`, `/roles`, `/permissions` |
| سازمان و دسترسی | `/tenants`, `/operating-units` |
| مشترک و اشتراک | `/subscribers` |
| کنتور و داده مرجع | `/meters`, `/meter-models`, `/communication-modules` |
| پایش و هشدار | `/alerts`, `/dashboard`, `/meters/{serialNumber}/monitoring`, `/telemetry`, `/usage`, `/alarms`, `/events` |
| فرمان و عملیات | `/command-catalog`, `/meters/{serialNumber}/commands`, `/requests`, `/firmware`, `/operations` |
| ممیزی و سلامت | `/audit/events`, `/healthz`, `/readyz` |

برای راهنمای جزئیات و نمونهٔ مصرف هشدارهای سراسری به [صفحهٔ هشدارها](03-هشدارهای-سراسری.md) مراجعه کنید. قرارداد کامل سایر مسیرها در فایل OpenAPI همان نسخه مرجع است.

پیشوندهای `/api`, `/api/v1` و `/api/v2` برای بسیاری از endpointها در کد ثبت شده‌اند. مسیرها و تفاوت‌های اختصاصی v2 در [فهرست endpointها](02-فهرست-endpointها.md) و `openapi-v2.yaml` مشخص شده‌اند. وجود مسیر در کد، به معنی مستندبودن همه جزئیات قرارداد در OpenAPI نیست.

## نگهداری Wiki

در تغییر API، ابتدا route و رفتار را با کد endpointها تطبیق دهید، سپس قرارداد OpenAPI متناظر و صفحات این Wiki را به‌روزرسانی کنید. اختلاف میان پیاده‌سازی و قرارداد باید در [وضعیت تطبیق](../api-front-alignment-status-fa.md) ثبت شود. از افزودن مثال یا فیلدی که در کد/قرارداد تأیید نشده خودداری کنید.
