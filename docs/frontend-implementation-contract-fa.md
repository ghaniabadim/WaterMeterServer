# قرارداد اجرایی پیاده‌سازی API در فرانت‌اند

این سند راهنمای پیاده‌سازی کلاینت فرانت است. منبع دقیق مسیرها، بدنه‌ها و schemaها فایل [`openapi-v2.yaml`](openapi-v2.yaml) است؛ در صورت اختلاف، OpenAPI مرجع فنی است و تصمیم‌های محصول ثبت‌شده در [`api-front-alignment-status-fa.md`](api-front-alignment-status-fa.md) مرجع رفتار محصول‌اند. کلاینت جدید فقط از `/api/v2` استفاده کند. مسیرهای `/api` و `/api/v1` برای کلاینت‌های قدیمی حفظ شده‌اند.

## تنظیم محیط و کلاینت

ریشهٔ API از تنظیم محیط خوانده شود و در کد صفحه‌ها تکرار نشود:

| محیط | API base |
|---|---|
| توسعهٔ محلی | `http://localhost:5080` |
| تست | `http://185.231.115.240:25080` |
| اصلی | نشانی HTTPS که هنگام انتشار از مسئول استقرار دریافت می‌شود؛ فعلاً در این سند تعیین نشده است |

مسیرهای بالا را بدون `/api/v2` در `API_BASE_URL` نگه دارید و prefix را فقط در یک API client اضافه کنید. برای فرانت مرورگری هیچ `X-Api-Key` یا راز ثابت سمت سرور قرار ندهید. origin فرانت جداگانه باید در CORS سرویس مجاز شود. محیط تست فعلی HTTP است؛ برای ورود اطلاعات واقعی یا نمایش `initialPassword` از آن استفاده نکنید.

## قرارداد درخواست و پاسخ

- درخواست JSON با `Content-Type: application/json` ارسال شود؛ آپلود firmware از `multipart/form-data` استفاده می‌کند.
- درخواست محافظت‌شده باید `Authorization: Bearer <accessToken>` داشته باشد.
- اگر context انتخاب شده باشد، درخواست‌های tenant/منطقه‌ای باید `X-Tenant-Code` و/یا `X-Operating-Unit-Id` را بفرستند. مقدارها فقط از گزینه‌های مجاز برگشتی سرور انتخاب شوند؛ دسترسی را با تغییر header دور نمی‌زنیم و سرور آن را اعتبارسنجی می‌کند.
- فهرست کاربران، مشترکان و کنتورها در v2 به شکل `{ items, total, limit, offset }` است. همهٔ endpointها صفحه‌بندی ندارند؛ به‌خصوص فهرست نقش‌ها، tenantها و واحدهای بهره‌برداری را مطابق schema همان endpoint مصرف کنید.
- timestamp ورودی باید ISO 8601 همراه `Z` یا offset باشد. بازهٔ زمانی `[from,to)` است. نمایش شمسی و تبدیل بازهٔ محلی به instant مسئولیت فرانت است؛ bucketهای روز/ماه API میلادی‌اند.
- پاسخ `202 Accepted` برای فرمان یعنی درخواست پذیرفته و صف‌بندی شده است، نه اینکه کنتور فرمان را اجرا کرده باشد.

الگوی پیشنهادی TypeScript برای client مرکزی:

```ts
type ApiProblem = {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  code?: string;
  traceId?: string;
};

type ApiPage<T> = {
  items: T[];
  total: number;
  limit: number;
  offset: number;
};

async function apiFetch<T>(path: string, init: RequestInit = {}): Promise<T> {
  const token = authStore.getAccessToken();
  const headers = new Headers(init.headers);
  if (token) headers.set("Authorization", `Bearer ${token}`);
  if (init.body && !(init.body instanceof FormData)) {
    headers.set("Content-Type", "application/json");
  }
  const tenant = contextStore.getTenantCode();
  const unit = contextStore.getOperatingUnitId();
  if (tenant) headers.set("X-Tenant-Code", tenant);
  if (unit) headers.set("X-Operating-Unit-Id", String(unit));

  const response = await fetch(`${API_BASE_URL}/api/v2${path}`, {
    ...init,
    headers,
  });
  if (response.status === 204) return undefined as T;
  const body = await response.json().catch(() => undefined);
  if (!response.ok) {
    if (response.status === 401) authStore.clearAndRedirectToLogin();
    throw new ApiError(response.status, body as ApiProblem | undefined);
  }
  return body as T;
}
```

این فقط الگو است؛ پیاده‌سازی باید refresh/login موازی، لغو درخواست‌ها هنگام خروج، جلوگیری از log شدن token/رمز، و تفاوت پاسخ بدون بدنه را در ساختار فعلی پروژه رعایت کند. token opaque است: نقش یا مجوز را از خود token یا مقدار ثابت فرانت استخراج نکنید.

## جریان نشست و ورود

1. `POST /auth/login` با `{ identifier, password }`؛ `identifier` نام کاربری، کد ملی یا شمارهٔ همراه ثبت‌شده است. فیلد `username` برای سازگاری پذیرفته می‌شود؛ ارقام فارسی/عربی ورودی کد ملی و همراه نرمال می‌شوند.
2. بلافاصله `GET /users/me` را بزنید و پروفایل، `mustChangePassword`، `permissions`، tenantها و واحدهای مجاز را بارگذاری کنید. `/auth/me` alias سازگار است.
3. اگر `mustChangePassword` برابر true است، کاربر را به جریان تغییر رمز ببرید و تا موفقیت آن، بخش‌های دیگر را باز نکنید. `POST /auth/password` برای تغییر رمز استفاده شود.
4. خروج با `POST /auth/logout` انجام شود؛ در هر `401` نشست محلی پاک و کاربر به ورود هدایت شود.

گذرواژهٔ جدید باید ۱۲ تا ۲۵۶ نویسه و شامل حرف کوچک، حرف بزرگ، عدد و نماد باشد. محدودیت تلاش ورود ممکن است `429` بدهد. API فعلاً کپچا ندارد.

## نگاشت صفحه‌ها به API

| صفحه/قابلیت | Endpointهای v2 | قرارداد اتصال |
|---|---|---|
| ورود و حساب | `POST /auth/login`, `GET /users/me`, `PATCH /users/me`, `POST /auth/logout`, `POST /auth/password` | نگهداری token در سازوکار امن فعلی برنامه؛ مجوزها و context از پاسخ سرور خوانده شود. ویرایش شمارهٔ همراه تا آماده‌شدن سرویس SMS با `409 mobile_verification_required` ممکن نیست. |
| مدیریت کاربران | `GET/POST /users`, `PUT /users/{id}`, `POST /users/{id}/reviews`, `DELETE /users/{id}`, `PATCH /users/{id}` برای بازیابی، `PUT /users/{id}/password` | queryهای `limit, offset, search, role, isActive, pendingReview, archived`؛ فهرست آرشیو با `archived=true`. ساخت موفق `201` ممکن است `initialPassword` یک‌باره بدهد؛ فقط همان لحظه نمایش داده شود و ذخیره/log نشود. |
| نقش‌ها و مجوزها | `GET/POST /roles`, `GET /permissions`, `PUT/DELETE /roles/{id}` | کاتالوگ فقط برای مدیر سامانه با `roles.manage`. نقش `admin` حذف‌ناپذیر است و کد/مجوز آن قفل است؛ نام قابل ویرایش است. حذف نقش دارای کاربر `409` می‌دهد. |
| Tenantها | `GET/POST /tenants`, `PUT /tenants/{id}` | فهرست درختی به شکل رکوردهای دارای `parentId`؛ گزینه‌های context از عضویت‌های `/users/me` ساخته شوند. |
| مناطق بهره‌برداری | `GET /operating-units/summary`, `GET/POST /operating-units`, `GET/PUT/DELETE /operating-units/{id}`, `POST /operating-units/{id}/restore` | کارت‌های تعداد واحد، کل کنتورها و کنتورهای با ارتباط پایدار را از summary بخوانید؛ مستقل از فیلتر و صفحه‌بندی جدول است و scope را رعایت می‌کند. آستانه از تنظیم مشترک سرور `Dashboard:RecentlySeenWithinMinutes` می‌آید و فرانت آن را ارسال نمی‌کند؛ وضعیت بر اساس `LastSeenAt` است، نه اتصال TCP زنده. شهرستان در API وجود ندارد. |
| مشترکان | `GET /subscribers/summary`, `GET/POST /subscribers`, `GET/PUT/DELETE /subscribers/{id}`, مسیرهای `/subscriptions` | آمار کارت‌ها را مستقل از جدول از summary بگیرید؛ `active` یعنی مشترک غیرآرشیوی با حداقل یک اشتراک فعال غیرآرشیوی، `inactive` بدون اشتراک فعال، `archived` همهٔ مشترکان آرشیوی. پاسخ `no-store` است و scope جاری رعایت می‌شود. فهرست همچنان صفحه‌بندی و فیلترهای خودش را دارد. |
| داشبورد | `GET /dashboard` | `from, to, granularity` الزامی؛ `operatingUnitId` برای داشبورد منطقه‌ای. آستانه از تنظیم مشترک سرور می‌آید و فرانت آن را ارسال نمی‌کند. تاریخ‌ها ISO با offset؛ تبدیل شمسی در UI. |
| فهرست و جزئیات کنتور | `GET /meters/summary`, `GET/POST /meters`, `GET/PUT /meters/{serialNumber}`, `PUT /meters/{serialNumber}/assignment`, مسیرهای آرشیو/بازیابی | کارت‌های «کل، پایدار، ناپایدار، دارای هشدار» را از summary بگیرید؛ summary به فیلترهای جدول وابسته نیست و scope جاری را رعایت می‌کند. آستانه فقط از تنظیم مشترک سرور می‌آید و فرانت آن را ارسال نمی‌کند؛ شمارش `unknownConnection` نیز در پاسخ برمی‌گردد. فهرست صفحه‌بندی‌شده و فیلترهایش مستقل می‌مانند. |
| فرم کنتور | `GET /meter-models`, `GET /communication-modules` | گزینه‌های معتبر را از API بگیرید. فعلاً مدل پروتکل الکترومغناطیسی و ماژول‌های 2G/4G/NB-IoT پشتیبانی می‌شوند؛ `simPhoneNumber` برای ماژول‌های سیم‌کارتی اجباری است؛ `communicationIccid` شناسهٔ سیم‌کارت و اختیاری است (اگر ارسال شود باید عددی باشد). از `requiresSimPhoneNumber` در کاتالوگ ماژول استفاده کنید؛ `requiresSimIccid` deprecated است. |
| پایش و سوابق | `/meters/{serialNumber}/monitoring`, `/telemetry`, `/usage`, `/alarms`, `/events`, `/operations`, `/requests`, `/settings` | پارامترها و schema هر کدام از OpenAPI خوانده شوند. وضعیت پمپ/برق/شیر ممکن است `null` باشد تا snapshot دریافت شود. |
| فرمان | `GET /command-catalog`, `POST /meters/{serialNumber}/commands`, `POST /meters/{serialNumber}/requests`, `GET /requests/{id}` | هر POST باید `Idempotency-Key` یکتا داشته باشد. پس از `202` با request id وضعیت نهایی را poll کنید؛ UI موفقیت را قبل از وضعیت نهایی نشان ندهد. |
| firmware و ممیزی | `POST /meters/{serialNumber}/firmware`, `GET /firmware/{id}`, `GET /audit/events` | firmware با multipart؛ مجوزهای `firmware.manage` و `audit.read` رعایت شود. |

نام دقیق فیلدهای request/response را از schemaهای OpenAPI تولید یا type-safe مصرف کنید؛ از ساختن DTO موازی با حدس در صفحه‌ها پرهیز کنید.

## مدیریت context و مجوز

- `GET /users/me` مرجع `permissions`, tenantها و واحدهای مجاز نشست است. تغییر tenant یا واحد، context فعال را به‌روز می‌کند و queryهای وابسته را دوباره بارگذاری می‌کند.
- `X-Tenant-Code` و `X-Operating-Unit-Id` را در یک محل مرکزی اضافه کنید. پارامتر `operatingUnitId` در query، جایی که OpenAPI تعریف کرده، جای header context را نمی‌گیرد؛ هر دو را مطابق endpoint بفرستید.
- منوها و دکمه‌ها بر اساس permission برگشتی مخفی/نمایش داده شوند، اما پاسخ `403/404` همچنان باید درست مدیریت شود؛ کنترل نهایی دسترسی در سرور است.
- نقش‌های اولیهٔ UI با کدهای `admin`, `support`, `technician`, `manager-l1`, `manager-l2`, `customer` شناخته می‌شوند. نمایش نام فارسی از پاسخ کاتالوگ نقش باشد، نه نگاشت اسمی ثابت.

## خطاها و رفتار رابط

خطاهای v2 از نوع `application/problem+json` و می‌توانند شامل `code` و `traceId` باشند. کلاینت باید بر status و `code` رفتار کند، نه متن محلی `detail` را برای منطق parse کند.

| HTTP | رفتار پیشنهادی |
|---|---|
| `400` | نمایش خطای ورودی کنار فرم/فیلد در صورت وجود جزئیات validation |
| `401` | پاک‌کردن نشست و رفتن به ورود |
| `403` | پیام عدم مجوز؛ context یا مجوز را در فرانت جعل نکنید |
| `404` | نمایش منبع ناموجود/غیرقابل‌دسترسی، بدون افشای scope دیگران |
| `409` | پیام تعارض قابل‌فهم (تکراری، نقش محافظت‌شده، محدودیت وابستگی، تأیید موبایل و غیره) |
| `429` | اعلام محدودیت و امکان تلاش مجدد پس از مکث |
| `5xx`/قطع شبکه | پیام خطای سرویس و امکان retry فقط برای درخواست‌های امن؛ فرمان POST فقط با همان idempotency key تکرار شود |

## مواردی که اکنون با API قابل تکمیل نیستند

- ارسال و تأیید کد پیامکی برای تغییر شمارهٔ همراه، تا انتخاب و راه‌اندازی provider پیامک در دسترس نیست.
- فهرست انتخاب Gateway/DCU برای LoRaWAN/MBus و انواع کنتور خارج از پروفایل پشتیبانی‌شده، تا تعریف مدل و قابلیت واقعی تجهیزات وجود ندارد.
- endpoint کاتالوگ رسمی استان/شهر وجود ندارد؛ فیلدهای موجود را فقط مطابق schema (در برخی فرم‌ها متن) مصرف کنید و مرجع ساختگی ایجاد نکنید.
- API نقشهٔ جغرافیایی اختصاصی نمی‌دهد. اگر نقشهٔ فرانت به مختصات/لایهٔ GIS نیاز دارد، قرارداد و منبع داده باید جداگانه تعیین شود.

## معیار پایان اتصال فرانت

اتصال وقتی آمادهٔ تحویل است که ورود/خروج و تغییر رمز، بارگذاری پروفایل و context، صفحه‌بندی و فیلترهای سه فهرست اصلی، ساخت/ویرایش/آرشیو/بازیابی منابع، مجوزهای نقش، داشبورد در context انتخابی، و ثبت فرمان با پیگیری وضعیت در محیط تست آزموده شوند؛ حالت‌های `401`, `403`, `404`, `409`, `429`, خطای شبکه و پاسخ‌های nullable هم در UI پوشش داده شوند. پیش از استفادهٔ اصلی، نسخهٔ HTTPS و origin مجاز CORS لازم است.
