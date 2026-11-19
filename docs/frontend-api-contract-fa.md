# قرارداد اتصال فرانت‌اند به API

این سند راهنمای مصرف API برای فرانت‌اند است. تعریف machine-readable نسخهٔ هدف در [`openapi-v2.yaml`](openapi-v2.yaml) است؛ همهٔ منابع فعلی از `/api/v2` در دسترس‌اند. قرارداد [`openapi-v1.yaml`](openapi-v1.yaml) و aliasهای قدیمی `/api` و `/api/v1` برای سازگاری نگه داشته شده‌اند. کلاینت‌های جدید باید به `/api/v2` متصل شوند.

## نشانی پایه

- محیط محلی: `http://localhost:5080`
- محیط تست VPS: `http://185.231.115.240:25080`
- سلامت فرایند: `GET /healthz`
- آمادگی اتصال دیتابیس: `GET /readyz`

محیط تست فعلی HTTP است. برای استفادهٔ بیرونی واقعی، فرانت‌اند و API باید پشت HTTPS قرار بگیرند. کلیدهای ثابت `X-Api-Key` مخصوص سرویس‌های مورد اعتماد سمت سرورند و نباید در کد مرورگر قرار بگیرند.

## ورود و نشست

1. `POST /api/v2/auth/login` با بدنهٔ `{ "username": "...", "password": "..." }` فراخوانی شود.
2. پاسخ موفق `200` شامل `accessToken`، `expiresAt` و نقش/محدودهٔ کاربر است.
3. در درخواست‌های بعدی هدر `Authorization: Bearer <accessToken>` ارسال شود.
4. `GET /api/v2/users/me` برای بازیابی نمایه، هویت و scope نشست است؛ مسیر `/auth/me` نیز برای سازگاری باقی است.
5. `POST /api/v2/auth/logout` نشست جاری را لغو می‌کند و `204` برمی‌گرداند. پس از `401` فرانت باید نشست محلی را پاک کرده و کاربر را به ورود برگرداند.

ورود حداکثر ۱۰ تلاش در پنجرهٔ ۵ دقیقه‌ای می‌پذیرد؛ در عبور از حد، `429` برمی‌گردد. توکن، opaque است؛ نقش و مجوز را از مقدار ثابت سمت مرورگر استنتاج نکنید و پاسخ `/auth/me` و وضعیت HTTP را ملاک قرار دهید.

رمز تازهٔ حساب در ثبت‌نام، reset مدیریتی و تغییر رمز باید ۸ تا ۲۵۶ نویسه و شامل حرف کوچک، حرف بزرگ، عدد و نماد باشد. `GET /auth/me` مقدار `mustChangePassword` را می‌دهد و تا تغییر رمز موقت، APIهای محافظت‌شده بسته می‌مانند. هنگام ساخت مدیریتی کاربر، Backend رمز موقت تصادفی می‌سازد و فقط یک‌بار در پاسخ `POST /users` با فیلد `initialPassword` برمی‌گرداند؛ فرانت آن را فقط همان لحظه به مدیر نشان دهد، در log یا storage ننویسد و برای تحویل امن به کاربر ارائه کند. پاسخ‌های فهرست و بعدی این فیلد را برنمی‌گردانند. انتقال این پاسخ باید روی HTTPS باشد. reset مدیریتی از رمز ارسالی مدیر استفاده می‌کند. تغییر اجباری رمز در ورود نخست `currentPassword` نمی‌خواهد؛ جریان عادی تغییر رمز آن را می‌خواهد. حداقل رمز bootstrap در تنظیمات استقرار جداست و ۱۲ نویسه است. تغییر شمارهٔ همراه در `PUT /auth/profile` تا پیکربندی ارائه‌دهندهٔ پیامک با `409 mobile_verification_required` رد می‌شود؛ endpoint ارسال یا تأیید کد فعلاً وجود ندارد.

## نقش‌ها و محدوده

طبق تصمیم محصول، UI باید مدیریت نقش‌ها را با API کاتالوگ پیاده کند: شش نقش اولیهٔ فرانت‌اند با کدهای `admin`، `support`، `technician`، `manager-l1`، `manager-l2` و `customer` حفظ می‌شوند و نقش‌های تازه نیز قابل ایجاد، ویرایش و حذف‌اند. کد نقش و مجوزها را از `/roles` و `/permissions` بخوانید و در کلاینت hard-code نکنید. فقط مدیر سامانه به مسیرهای کاتالوگ نقش دسترسی دارد. نقش `admin` محافظت‌شده است: حذف و تغییر کد یا مجوزهایش رد می‌شود، ولی نامش قابل ویرایش است. پنج نقش اولیهٔ دیگر قابل ویرایش‌اند؛ هر نقشی که به کاربر اختصاص دارد تا بازانتساب کاربران حذف نمی‌شود. کاربری با مجوز `users.manage` می‌تواند کاربران را فقط در Tenantهای مجاز و واحدهای بهره‌برداری مجاز خود مدیریت کند؛ نقش‌های قابل انتساب نیز نباید مجوزی فراتر از مجوزهای مدیر داشته باشند.

برای `GET /api/v2/users`، مجوز `users.manage` به‌تنهایی کافی است و `data.read` لازم نیست. این اجازه فقط فهرست کاربران را پوشش می‌دهد؛ tenant و واحد بهره‌برداری همچنان در سمت سرور محدود می‌شوند و کاربر تفویض‌شده نمی‌تواند محدودهٔ خارج از دسترسی خود را بخواند یا انتخاب کند.

مجوزهای زیر فقط seed فعلی migration هستند، نه ماتریس نهایی تأییدشده؛ تغییر آن‌ها از کاتالوگ نقش‌ها ممکن است:

| کد نقش | مجوزهای seed فعلی |
|---|---|
| `admin` | همهٔ مجوزهای پشتیبانی‌شده |
| `support` | `data.read`, `data.write`, `commands.read`, `commands.write`, `firmware.manage` |
| `technician` | `data.read`, `data.write`, `commands.read` |
| `manager-l1` | `data.read`, `data.write` |
| `manager-l2` | `data.read`, `data.write` |
| `customer` | `data.read` |

هر کاربر می‌تواند به چند tenant و چند واحد بهره‌برداری منتسب باشد. برای انتخاب context فعال، `X-Tenant-Code` و `X-Operating-Unit-Id` بفرستید؛ سرور عضویت و محدودهٔ مجاز را اعتبارسنجی می‌کند و همهٔ queryها را به آن محدود می‌سازد. در `/auth/me` فهرست tenantها، واحدهای مجاز، context فعال و آرایهٔ `permissions` مؤثر نقش جاری برگردانده می‌شود؛ فرانت برای منوهای شرطی باید همین مجوزها را بخواند، نه کاتالوگ مدیریتی `/roles`. تغییر مجوز نقش در درخواست API بعدی اعمال می‌شود. سرور مرجع نهایی دسترسی است؛ مخفی‌کردن منو در فرانت کنترل امنیتی نیست.

داده‌های بیرون از محدوده ممکن است `404` برگردانند تا وجود منبع افشا نشود. عملیات ممنوع به‌دلیل نقش معمولاً `403` است. فرانت‌اند باید خطاهای مجوز را از روی status نمایش دهد، نه این‌که صرفاً دکمه‌ها را مخفی کند.

## گروه endpointها

قرارداد کامل هر عملیات در OpenAPI است. فهرست زیر نمای کلی routeهای نسخه‌دار را نشان می‌دهد:

### احراز هویت و کاربران

- `POST /api/v2/auth/login`
- `POST /api/v2/auth/register` — ثبت درخواست کاربر با وضعیت بررسی
- `GET /api/v2/users/me` — نمایه و scope کاربر جاری
- `PATCH /api/v2/users/me` — فقط فیلدهای ارسالی را به‌روزرسانی می‌کند؛ null نادیده گرفته می‌شود و رشتهٔ خالی فیلدهای nullable را پاک می‌کند
- `GET /api/v2/auth/me`, `PUT /api/v2/auth/profile` — aliasهای سازگار قدیمی
- `POST /api/v2/auth/logout`
- `POST /api/v2/auth/password`
- `GET|POST /api/v2/users`
- `PUT /api/v2/users/{id}`
- `POST /api/v2/users/{id}/reviews` — ثبت تصمیم تأیید/رد درخواست ثبت‌نام
- `DELETE /api/v2/users/{id}` — آرشیو نرم
- `PATCH /api/v2/users/{id}` با `{ "isArchived": false }` — بازیابی از آرشیو
- `PUT /api/v2/users/{id}/password` — بازنشانی گذرواژه
- `GET|POST /api/v2/roles`, `GET|PUT|DELETE /api/v2/roles/{id}`
- `GET /api/v2/permissions`
- `GET|POST /api/v2/tenants`, `PUT /api/v2/tenants/{id}`

### مشترکان و مناطق بهره‌برداری

- `GET|POST /api/v2/subscribers`
- `GET|PUT|DELETE /api/v2/subscribers/{id}`
- `POST /api/v2/subscribers/{id}/subscriptions`
- `PUT|DELETE /api/v2/subscribers/{id}/subscriptions/{subscriptionId}`
- `GET|POST /api/v2/operating-units`
- `GET|PUT|DELETE /api/v2/operating-units/{id}`

### داشبورد، مدل و کنتورها

- `GET /api/v2/dashboard?from=...&to=...&granularity=hourly|daily|monthly&recentWithinMinutes=...`
- `GET /api/v2/meter-models`
- `GET /api/v2/communication-modules`
- `GET|POST /api/v2/meters`
- `GET|PUT /api/v2/meters/{serialNumber}`
- `PUT /api/v2/meters/{serialNumber}/assignment`

**محدودیت‌های دادهٔ مرجع فعلی:** `GET /meter-models` فقط مدل‌های فعال و دارای پروتکل پشتیبانی‌شدهٔ الکترومغناطیسی را می‌دهد؛ `GET /communication-modules` فعلاً فقط 2G، 4G و NB-IoT را برمی‌گرداند. در backend فعلی موجودیت/endpoint انتخاب Gateway یا DCU و کاتالوگ استاندارد استان/شهر وجود ندارد. بنابراین جریان انتخاب Gateway/DCU برای LoRaWAN/MBus و dropdownهای مبتنی بر مرجع استان/شهر تا افزودن کاتالوگ معتبر backend قابل اتصال نیستند. برای پشتیبانی از انواع یا پروفایل‌های بیشتر کنتور، مدل پروتکل و capability معتبر لازم است؛ صرف افزودن گزینهٔ نمایشی، پشتیبانی اجرایی ایجاد نمی‌کند.

هنگام ساخت و ویرایش کنتور، `communicationModuleCode` الزامی است و باید از کاتالوگ فعلی انتخاب شود. برای سه ماژول سلولی فعلی (`2g`, `4g`, `nb-iot`)، `communicationIccid` نیز لازم است؛ شمارهٔ تلفن سیم‌کارت را جداگانه در `simPhoneNumber` بفرستید. دادهٔ قدیمی می‌تواند همچنان ماژول نداشته باشد، اما API آن را برای ثبت/ویرایش جدید نمی‌پذیرد.

### پایش و سوابق کنتور

- `GET /api/v2/meters/{serialNumber}/monitoring`
- `GET /api/v2/meters/{serialNumber}/telemetry`
- `GET /api/v2/meters/{serialNumber}/usage?granularity=hourly|daily|monthly&from=...&to=...`
- `GET /api/v2/meters/{serialNumber}/alarms`
- `GET /api/v2/meters/{serialNumber}/events`
- `GET /api/v2/meters/{serialNumber}/operations`
- `GET /api/v2/meters/{serialNumber}/requests`
- `GET /api/v2/meters/{serialNumber}/settings`

### فرمان و firmware

- `GET /api/v2/command-catalog?serialNumber=...`
- `POST /api/v2/meters/{serialNumber}/commands` — فرمان سطح بالا
- `POST /api/v2/meters/{serialNumber}/requests` — فرمان خام/دسته‌ای
- `GET /api/v2/requests/{id}` — وضعیت و تلاش‌های فرمان
- `POST /api/v2/meters/{serialNumber}/firmware` — multipart upload
- `GET /api/v2/firmware/{id}`

هر دو endpoint ثبت فرمان هدر `Idempotency-Key` یکتا می‌خواهند. درخواست پذیرفته‌شده `202 Accepted` یعنی فرمان وارد صف شده است؛ به معنی ارسال، اجرا یا موفقیت کنتور نیست. وضعیت نهایی را با `GET /api/v2/requests/{id}` و تاریخچه را از مسیر requests/operations بخوانید. استفادهٔ دوباره از همان کلید با محتوای متفاوت `409 Conflict` می‌دهد.

### ممیزی و سلامت

- `GET /api/v2/audit/events` — فقط برای `SystemAdministrator` دارای مجوز `audit.read`.
- `GET /healthz` و `GET /readyz` — عمومی؛ readiness دسترسی دیتابیس را هم بررسی می‌کند.

## قواعد پاسخ و خطا

- timestampها ISO 8601 با timezone صریح‌اند و API لحظه‌ها را به UTC نرمال می‌کند. `from/to` بازهٔ `[from,to)` هستند. bucket ساعتی مصرف UTC است؛ bucket روزانه/ماهانه بر اساس timezone هر Tenant و تقویم میلادی ساخته می‌شود. برای daily/monthly اگر بازه بخشی از bucket را هم‌پوشانی کند، کل مقدار bucket برمی‌گردد؛ فرانت کلیدهای میلادی را برای نمایش شمسی تبدیل کند. داشبورد بدون Tenant واحد ممکن است کلید روز/ماه محلی هم‌نام چند Tenant را با هم جمع کند.
- در `/api/v2`، فهرست صفحه‌بندی‌شدهٔ کاربران، مشترکین و کنتورها envelope از نوع `{ items, total, limit, offset }` دارد؛ `X-Total-Count` نیز برای سازگاری قابل استفاده است. فهرست‌های legacy در `/api` و `/api/v1` شکل قبلی را حفظ می‌کنند. فیلترهای کاربر شامل `pendingReview` و `archived` هستند؛ پیش‌فرض، کاربرهای آرشیونشده است.
- کدهای متداول: `200` خواندن/ویرایش موفق، `201` ساخت، `202` پذیرش ناهم‌زمان، `204` موفق بدون بدنه، `400` ورودی نامعتبر، `401` نشست نامعتبر/منقضی، `403` نقش غیرمجاز، `404` منبع ناموجود یا بیرون از scope، `409` تعارض، `429` محدودیت نرخ.
- خطاهای `/api/v2` با `application/problem+json` و فیلدهای RFC 9457، به‌علاوهٔ `code` پایدار و `traceId` برمی‌گردند؛ `detail` ممکن است پیام فارسی داشته باشد. خطاهای `/api` و `/api/v1` شکل پیشین را نگه می‌دارند.

## CORS برای فرانت جداگانه

اگر فرانت روی origin دیگری اجرا می‌شود، origin دقیق آن (شامل scheme و port، مثل `https://mdm.example.com`) باید در تنظیم `Api__AllowedOrigins__0` سرویس API قرار بگیرد و worker با تنظیم جدید بازراه‌اندازی شود. اگر فرانت از همان origin خود API سرو شود، تنظیم جداگانهٔ CORS لازم نیست. از wildcard همراه با credential استفاده نکنید.

نمونهٔ `fetch`:

```js
const response = await fetch(`${API_BASE}/api/v2/meters?limit=50&offset=0`, {
  headers: { Authorization: `Bearer ${accessToken}` }
});
if (response.status === 401) {
  // پاک‌کردن نشست و هدایت به صفحهٔ ورود
}
if (!response.ok) throw new Error(`API error ${response.status}`);
const page = await response.json();
```
