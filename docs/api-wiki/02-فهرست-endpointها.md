# فهرست endpointها

این فهرست بر اساس `MapGet/MapPost/MapPut/MapPatch/MapDelete` در `WaterMeterServer.WorkerService/Api` و routeهای سلامت در `Program.cs` تهیه شده است. پارامترهای بدنه و پاسخ را از OpenAPI و کد همان handler بخوانید. route با `{id:long}` در این صفحه به شکل `{id}` آمده است.

## سلامت و ورود

| متد | مسیر | منبع |
|---|---|---|
| GET | `/healthz` | `Program.cs` |
| GET | `/readyz` | `Program.cs` |
| POST | `/api/auth/login`, `/api/v1/auth/login`, `/api/v2/auth/login` | `Program.cs` |
| GET | `/api/v2/locations/provinces` | `LocationEndpoints`؛ کاتالوگ عمومی استان‌ها |
| GET | `/api/v2/locations/provinces/{provinceCode}/counties` | `LocationEndpoints`؛ شهرستان‌های استان |
| POST | `/api[/{version}]/auth/register` | `UserEndpoints` |
| GET | `/api[/{version}]/auth/me`, `/api/v2/users/me` | `UserEndpoints` |
| PUT | `/api[/{version}]/auth/profile` | `UserEndpoints` |
| PATCH | `/api/v2/users/me` | `UserEndpoints` |
| POST | `/api[/{version}]/auth/logout`, `/api[/{version}]/auth/password` | `UserEndpoints` |

در ردیف‌های دارای `/api[/{version}]` منظور مسیرهای جداگانه `/api`, `/api/v1` و `/api/v2` است، مگر جایی که فقط v2 ذکر شده باشد.

## کاربران، نقش و مجوز

| متد | مسیر | منبع |
|---|---|---|
| GET | `/api/v2/users/summary` | `UserEndpoints` |
| GET, POST | `/api[/{version}]/users` | `UserEndpoints` |
| PUT, DELETE | `/api[/{version}]/users/{id}` | `UserEndpoints` |
| PATCH | `/api/v2/users/{id}` | `UserEndpoints`؛ تغییر وضعیت آرشیو و فقط برای بازیابی از آرشیو |
| POST | `/api[/{version}]/users/{id}/review`, `/api/v2/users/{id}/reviews` | `UserEndpoints` |
| POST | `/api[/{version}]/users/{id}/restore` | `UserEndpoints` |
| POST | `/api[/{version}]/users/{id}/password` | `UserEndpoints` |
| PUT | `/api/v2/users/{id}/password` | `UserEndpoints` |
| GET | `/api[/{version}]/roles`, `/api[/{version}]/permissions` | `RoleDefinitionEndpoints` |
| POST | `/api[/{version}]/roles` | `RoleDefinitionEndpoints` |
| PUT, DELETE | `/api[/{version}]/roles/{id}` | `RoleDefinitionEndpoints` |

## tenant، واحد بهره‌برداری، مشترک و اشتراک

| متد | مسیر | منبع |
|---|---|---|
| GET, POST | `/api[/{version}]/tenants` | `TenantEndpoints` |
| PUT | `/api[/{version}]/tenants/{id}` | `TenantEndpoints` |
| GET, POST | `/api[/{version}]/operating-units` | `OperatingUnitEndpoints` |
| GET, PUT, PATCH, DELETE | `/api[/{version}]/operating-units/{id}` | `OperatingUnitEndpoints` (PATCH فقط v2) |
| POST | `/api[/{version}]/operating-units/{id}/restore` | `OperatingUnitEndpoints` |
| GET, POST | `/api[/{version}]/subscribers` | `SubscriberEndpoints` |
| GET, PUT, PATCH, DELETE | `/api[/{version}]/subscribers/{id}` | `SubscriberEndpoints` (PATCH فقط v2) |
| POST | `/api[/{version}]/subscribers/{id}/restore` | `SubscriberEndpoints` |
| POST | `/api[/{version}]/subscribers/{id}/subscriptions` | `SubscriberEndpoints` |
| PUT, DELETE | `/api[/{version}]/subscribers/{id}/subscriptions/{subscriptionId}` | `SubscriberEndpoints` |

## کنتور، مدل و ارتباط

| متد | مسیر | منبع |
|---|---|---|
| GET | `/api[/{version}]/meters` | `MeterEndpoints` |
| POST | `/api[/{version}]/meters` | `MeterEndpoints` |
| GET, PUT, PATCH, DELETE | `/api[/{version}]/meters/{serialNumber}` | `MeterEndpoints` (PATCH فقط v2) |
| POST | `/api[/{version}]/meters/{serialNumber}/restore` | `MeterEndpoints` |
| PUT | `/api[/{version}]/meters/{serialNumber}/assignment` | `MeterEndpoints` |
| GET | `/api[/{version}]/meter-models`, `/api[/{version}]/communication-modules` | `MeterEndpoints` |

## پایش، داده و هشدار

| متد | مسیر | منبع |
|---|---|---|
| GET | `/api[/{version}]/meters/{serialNumber}/monitoring` | `MeterMonitoringEndpoints` |
| GET | `/api[/{version}]/meters/{serialNumber}/telemetry` | `MeterMonitoringEndpoints` |
| GET | `/api[/{version}]/meters/{serialNumber}/usage` | `MeterMonitoringEndpoints` |
| GET | `/api[/{version}]/meters/{serialNumber}/alarms` | `MeterMonitoringEndpoints` |
| GET | `/api[/{version}]/meters/{serialNumber}/events` | `MeterMonitoringEndpoints` |
| GET | `/api/v2/alerts` | `AlertEndpoints` |
| GET | `/api[/{version}]/dashboard` | `DashboardEndpoints` |

## فرمان، درخواست، firmware و ممیزی

| متد | مسیر | منبع |
|---|---|---|
| GET | `/api[/{version}]/command-catalog` | `SmartCommandEndpoints` |
| POST | `/api[/{version}]/meters/{serialNumber}/commands` | `SmartCommandEndpoints` |
| POST | `/api[/{version}]/meters/{serialNumber}/firmware` | `SmartCommandEndpoints` |
| GET | `/api[/{version}]/firmware/{id}` | `SmartCommandEndpoints` |
| GET | `/api[/{version}]/meters/{serialNumber}/requests` | `CommandRequestEndpoints` |
| POST | `/api[/{version}]/meters/{serialNumber}/requests` | `CommandRequestEndpoints` |
| GET | `/api[/{version}]/meters/{serialNumber}/settings` | `CommandRequestEndpoints` |
| GET | `/api[/{version}]/requests/{id}` | `CommandRequestEndpoints` |
| GET | `/api[/{version}]/meters/{serialNumber}/operations` | `OperationHistoryEndpoints` |
| GET | `/api[/{version}]/audit/events` | `AuditEventEndpoints` |

## مواردی که باید هنگام استفاده بررسی شوند

- بعضی منابع routeهای alias دارند و بعضی، مانند `/api/v2/alerts`، فقط در v2 ثبت شده‌اند. وجود مسیر در یک نسخه را به نسخه دیگر تعمیم ندهید.
- نام routeها و فهرست بالا وجود handler را نشان می‌دهد، نه اینکه هر کاربر مجاز به اجرای آن باشد.
- `PATCH /api/v2/users/{id}` برای تغییر فیلدهای کاربر نیست: handler فقط بازیابی از آرشیو را می‌پذیرد و آرشیوکردن را به `DELETE` واگذار می‌کند. `PATCH /api/v2/users/me` برای نمایه خود کاربر است.
- `PATCH` در کد v2 برای مشترک، واحد بهره‌برداری و کنتور نیز ثبت شده است؛ مسیرهای `PUT` قدیمی در API باقی‌اند.
- برخی شرح‌ها یا پاسخ‌های OpenAPI ممکن است نسبت به کد عقب/جلو باشند. پیش از تولید کلاینت، schema را با handler فعلی مقایسه و اختلاف را ثبت کنید.
