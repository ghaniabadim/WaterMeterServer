# قرارداد اتصال فرانت‌اند به API

این سند راهنمای مصرف API برای فرانت‌اند است. تعریف machine-readable نسخهٔ هدف در [`openapi-v2.yaml`](openapi-v2.yaml) است؛ همهٔ منابع فعلی از `/api/v2` در دسترس‌اند. قرارداد [`openapi-v1.yaml`](openapi-v1.yaml) و aliasهای قدیمی `/api` و `/api/v1` برای سازگاری نگه داشته شده‌اند. کلاینت‌های جدید باید به `/api/v2` متصل شوند.

## نشانی پایه

- محیط محلی: `http://localhost:5080`
- محیط تست VPS: `http://185.231.115.240:25080`
- سلامت فرایند: `GET /healthz`
- آمادگی اتصال دیتابیس: `GET /readyz`

محیط تست فعلی HTTP است. برای استفادهٔ بیرونی واقعی، فرانت‌اند و API باید پشت HTTPS قرار بگیرند. کلیدهای ثابت `X-Api-Key` مخصوص سرویس‌های مورد اعتماد سمت سرورند و نباید در کد مرورگر قرار بگیرند.

این قرارداد، وضعیت API در سورس و بستهٔ کاندید مورخ ۲۸ نوامبر ۲۰۲۶ را توصیف می‌کند. تغییر الزام `simPhoneNumber` و اختیاری‌شدن `communicationIccid` در image کاندید ساخته شده، اما هنوز روی VPS فعال نشده است؛ نسخهٔ فعال VPS همچنان نسخهٔ قبلی است. این قرارداد را برای پیاده‌سازی محلی/آماده‌سازی فرانت استفاده کنید و تا اعلام استقرار، فرض نکنید محیط VPS این تغییر را اجرا می‌کند. برای توسعهٔ محلی از `localhost:5080` استفاده کنید.

## ورود و نشست

1. `POST /api/v2/auth/login` با بدنهٔ `{ "identifier": "...", "password": "..." }` فراخوانی شود؛ `identifier` نام کاربری، کد ملی یا شمارهٔ همراه ثبت‌شده است. برای سازگاری، `username` قدیمی نیز پذیرفته می‌شود. ارقام فارسی و عربی در کد ملی/تلفن به رقم لاتین تبدیل می‌شوند؛ شماره باید با مقدار ثبت‌شده یکسان باشد.
   اگر شناسه به بیش از یک حساب برسد، ورود با پاسخ عمومی `401` رد می‌شود؛ مقدار کد ملی/همراه در حساب‌ها باید یکتا نگه داشته شود.
2. پاسخ موفق `200` شامل `accessToken`، `expiresAt` و نقش/محدودهٔ کاربر است.
3. در درخواست‌های بعدی هدر `Authorization: Bearer <accessToken>` ارسال شود.
4. `GET /api/v2/users/me` برای بازیابی نمایه، هویت و scope نشست است؛ مسیر `/auth/me` نیز برای سازگاری باقی است.
5. `POST /api/v2/auth/logout` نشست جاری را لغو می‌کند و `204` برمی‌گرداند. پس از `401` فرانت باید نشست محلی را پاک کرده و کاربر را به ورود برگرداند.

ورود حداکثر ۱۰ تلاش در پنجرهٔ ۵ دقیقه‌ای می‌پذیرد؛ در عبور از حد، `429` برمی‌گردد. توکن، opaque است؛ نقش و مجوز را از مقدار ثابت سمت مرورگر استنتاج نکنید و پاسخ `/auth/me` و وضعیت HTTP را ملاک قرار دهید.

رمز تازهٔ حساب در ثبت‌نام، reset مدیریتی و تغییر رمز باید ۱۲ تا ۲۵۶ نویسه و شامل حرف کوچک، حرف بزرگ، عدد و نماد باشد. `GET /auth/me` مقدار `mustChangePassword` را می‌دهد و تا تغییر رمز موقت، APIهای محافظت‌شده بسته می‌مانند. هنگام ساخت مدیریتی کاربر، Backend رمز موقت تصادفی می‌سازد و فقط یک‌بار در پاسخ `POST /users` با فیلد `initialPassword` برمی‌گرداند؛ فرانت آن را فقط همان لحظه به مدیر نشان دهد، در log یا storage ننویسد و برای تحویل امن به کاربر ارائه کند. پاسخ‌های فهرست و بعدی این فیلد را برنمی‌گردانند. انتقال این پاسخ باید روی HTTPS باشد. reset مدیریتی از رمز ارسالی مدیر استفاده می‌کند. تغییر اجباری رمز در ورود نخست `currentPassword` نمی‌خواهد؛ جریان عادی تغییر رمز آن را می‌خواهد. حداقل رمز bootstrap در تنظیمات استقرار جداست و ۱۲ نویسه است. تغییر شمارهٔ همراه در `PUT /auth/profile` تا پیکربندی ارائه‌دهندهٔ پیامک با `409 mobile_verification_required` رد می‌شود؛ endpoint ارسال یا تأیید کد فعلاً وجود ندارد.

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
- `GET /api/v2/users/summary` — آمار کاربران در scope مجاز، بدون اعمال فیلترهای جدول و با `Cache-Control: no-store`
- `GET|POST /api/v2/users`
- `PUT /api/v2/users/{id}`
- `POST /api/v2/users/{id}/reviews` — ثبت تصمیم تأیید/رد درخواست ثبت‌نام
- `DELETE /api/v2/users/{id}` — آرشیو نرم
- `PATCH /api/v2/users/{id}` با `{ "isArchived": false }` — بازیابی از آرشیو
- `PUT /api/v2/users/{id}/password` — بازنشانی گذرواژه
- `GET|POST /api/v2/roles`, `GET|PUT|DELETE /api/v2/roles/{id}`
- `GET /api/v2/permissions`
- `GET|POST /api/v2/tenants`, `PUT /api/v2/tenants/{id}`

`GET /api/v2/users` فیلترهای چندانتخابی `roles`، `tenantCodes` و `operatingUnitIds` را با query parameter تکراری می‌پذیرد؛ برای نمونه `?roles=technician&roles=manager-l1&tenantCodes=tenant-a&operatingUnitIds=12`. همهٔ مقادیر باید در محدودهٔ مدیریت کاربر باشند؛ مقدار خارج از محدوده `403` می‌دهد. `search` نام، نام کاربری، شناسهٔ ملی و تلفن همراه را جست‌وجو می‌کند. مرتب‌سازی server-side با `sortBy=username|fullName|name|nationalId|identityNumber|role|createdAt|isActive|active|mobilePhone|phone|organization|organizations` و `sortDirection=asc|desc` است. `archiveState=active|archived|all` وضعیت آرشیو را تعیین می‌کند؛ برای سازگاری پارامتر قدیمی `archived` نیز حفظ شده است.

`GET /api/v2/users/summary` همان مجوز `users.manage` و scope tenant/واحد مجاز فهرست کاربران را رعایت می‌کند. این endpoint فیلترهای جدول را نمی‌پذیرد و آمار را فقط با scope و وضعیت آرشیو می‌سازد: `active` کاربر فعال و تأییدشدهٔ آرشیونشده، `inactive` کاربر غیرفعال و تأییدشدهٔ آرشیونشده، `pendingReview` کاربر منتظر بررسی و آرشیونشده، و `archived` همهٔ کاربران آرشیوشده مستقل از وضعیت دیگر است. دسته‌ها هم‌پوشانی ندارند؛ `total` جمع هر چهار دسته و `nonArchivedTotal` جمع سه دستهٔ غیرآرشیوی است. پاسخ `Cache-Control: no-store` دارد.

### مشترکان و مناطق بهره‌برداری

برای فهرست استان‌ها از `GET /api/v2/locations/provinces` استفاده کنید؛ کاتالوگ عمومی و قابل cache تا ۲۴ ساعت است و نسخهٔ آن در پاسخ `version` و هدر `X-Location-Catalog-Version` اعلام می‌شود. شهرستان در API ارائه نمی‌شود و هیچ endpoint یا فیلد `county` وجود ندارد. `province` و `city` جدا هستند و شهر فعلاً متن آزاد است.

- `GET|POST /api/v2/subscribers`
- `GET /api/v2/subscribers/summary` — شمار مشترکین فعال، غیرفعال و آرشیوی در scope فعال؛ مستقل از فیلترهای جدول؛ پاسخ `Cache-Control: no-store` دارد.
- `GET|PUT|DELETE /api/v2/subscribers/{id}`
- `POST /api/v2/subscribers/{id}/subscriptions`
- `PUT|DELETE /api/v2/subscribers/{id}/subscriptions/{subscriptionId}`

در `GET /api/v2/subscribers`، `search` نام، کد ملی، تلفن‌ها، نوع پیام‌رسان، شمارهٔ اشتراک و سریال کنتور متصل را جست‌وجو می‌کند. هر مورد `subscriptions` فیلد `meterSerialNumbers` دارد که شماره‌سریال کنتورهای غیرآرشیوشدهٔ متصل را برمی‌گرداند؛ همین رابطه در `GET /api/v2/subscribers/{id}` نیز موجود است. فیلترهای چندانتخابی `operatingUnitIds`، `provinces`، `cities`، `nationalIds`، `names`، `messagingPlatforms` و `meterSerialNumbers` به‌صورت query parameter تکراری فرستاده می‌شوند. مرتب‌سازی صفحه‌بندی‌شده با `sortBy=name|nationalId|identityNumber|province|city|createdAt|landline|mobile|messenger|address|subscriptions|meters` و `sortDirection=asc|desc` انجام می‌شود. `archiveState=active|archived|all` آرشیو مشترک و اشتراک‌های تودرتو را کنترل می‌کند. شناسه‌های واحد باید در محدودهٔ دسترسی کاربر باشند.

برای کارت‌های صفحهٔ مشترکین، `GET /api/v2/subscribers/summary` را جداگانه فراخوانی کنید. شمارش به فیلترهای جست‌وجو، مرتب‌سازی و صفحه‌بندی جدول وابسته نیست و فقط Tenant/واحدهای مجاز و context فعال را رعایت می‌کند. `active` یعنی مشترک غیرآرشیوی با دست‌کم یک اشتراک فعال و غیرآرشیوی؛ `inactive` یعنی مشترک غیرآرشیوی بدون اشتراک فعال غیرآرشیوی؛ `archived` شامل همهٔ مشترکین آرشیوی مستقل از اشتراک است؛ `total` جمع این دسته‌هاست.

جریان ساخت مطابق تصمیم محصول: `POST /api/v2/subscribers` مشخصات مشترک و آرایهٔ `subscriptions` شامل `accountNumber`, `isActive` و `operatingUnitId` را یکجا ثبت می‌کند. پس از ساخت کنتور، `PUT /api/v2/meters/{serialNumber}/assignment` با `subscriptionId` برگشتی از پاسخ، کنتور را متصل می‌کند. شماره‌سریال‌های متصل در پاسخ جزئیات/فهرست مشترک بعدی نمایش داده می‌شوند؛ در پاسخ اولیه هنوز کنتوری وصل نیست.
- `GET /api/v2/operating-units/summary` — کارت‌های صفحهٔ مناطق بهره‌برداری را با `operatingUnitCount`, `meterCount` و `stableConnectionMeterCount` برمی‌گرداند؛ مستقل از فیلتر و صفحه‌بندی جدول، محدود به tenant/واحدهای مجاز و دارای `Cache-Control: no-store` است. آستانه فقط از تنظیم مشترک سرور `Dashboard:RecentlySeenWithinMinutes` خوانده می‌شود؛ فرانت آن را ارسال نمی‌کند و پاسخ مقدار مؤثر را برمی‌گرداند. `stableConnectionMeterCount` بر پایهٔ `LastSeenAt` است و به معنی اتصال TCP زنده نیست.
- `GET|POST /api/v2/operating-units` — GET صفحه‌بندی‌شده با `limit`, `offset`, و `total`; `parentId` ریشه‌ها یا فرزندان یک والد را می‌گیرد تا Tree Grid هر سطح را جداگانه واکشی کند. فیلتر شمار فرزندان و کنتورها با `minimumChildCount`, `maximumChildCount`, `minimumMeterCount`, `maximumMeterCount` و مرتب‌سازی فرزند با `sortBy=children` پشتیبانی می‌شود. پاسخ شامل `childCount`, `meterCount` و اطلاعات رابط انتخاب‌شده از کاربر (`contactUserName`, `contactUserMobilePhone`) است. `archiveState=active|archived|all` برای فهرست آرشیو فقط در دسترسی مدیر سامانه قابل استفاده است.
- `GET|PUT|DELETE /api/v2/operating-units/{id}`

### داشبورد، مدل و کنتورها

- `GET /api/v2/dashboard?from=...&to=...&granularity=hourly|daily|monthly`
- `GET /api/v2/dashboard/map?operatingUnitId=...&south=...&west=...&north=...&east=...` — نقاط نصب صفحه‌بندی‌شده برای نقشه، همراه نام مشترک/اشتراک، منطقه و وجود هشدار فعال؛ حداکثر ۵۰۰۰ نقطه در هر صفحه.
- `GET /api/v2/meter-models`
- `GET /api/v2/communication-modules`
- `GET|POST /api/v2/meters`
- `GET|PUT /api/v2/meters/{serialNumber}`
- `PUT /api/v2/meters/{serialNumber}/assignment`

پاسخ داشبورد شمارهای مشتق‌شدهٔ `stableConnectionMeters`، `unstableConnectionMeters` و `unknownConnectionMeters` را نیز برمی‌گرداند، اما طبق تصمیم محصول وضعیت اتصال و NRW خارج از V1 هستند؛ فرانت در این نسخه این شمارها را مصرف نکند. در صورت نیاز به زمان آخرین مشاهده، `lastSeenAt` را فقط به‌عنوان timestamp نمایش دهید، نه وضعیت یا کیفیت اتصال.

`GET /api/v2/meters` علاوه بر فیلترهای تکی قدیمی، فیلتر چندانتخابی `statuses`، `operatingUnitIds`، `subscriberIds`، `communicationModuleCodes`، `modelCodes` و `simOperators` را با پارامترهای تکراری می‌پذیرد؛ مانند `?statuses=1&statuses=2&operatingUnitIds=12&operatingUnitIds=18`. هر واحد بهره‌برداری باید در scope کاربر باشد. فیلتر `hasAlert` وجود هشدار فعال در snapshot را مشخص می‌کند؛ `minimumAlertCount` و `maximumAlertCount` بازهٔ تعداد هشدار را می‌سازند. `archiveState=active|archived|all` وضعیت آرشیو را تعیین می‌کند و دیدن آرشیو فقط برای مدیر سامانه مجاز است. مرتب‌سازی بر اساس سریال، وضعیت عملیاتی، زمان آخرین مشاهده/قرائت، مدل، اپراتور، شمارهٔ تلفن سیم‌کارت، مشترک، اشتراک، منطقه، مصرف تجمعی مثبت و تعداد هشدار پشتیبانی می‌شود. فیلترهای تاریخ آخرین قرائت نیز سمت سرور اعمال می‌شوند.

برای کارت‌های صفحهٔ کنتورها، `GET /api/v2/meters/summary` را جدا از جدول بخوانید. پاسخ به فیلترهای جدول وابسته نیست، ولی Tenant و واحدهای مجاز و context فعال را رعایت می‌کند. فقط کنتورهای غیرآرشیوی شمرده می‌شوند. `stableConnection` و `unstableConnection` بر اساس `LastSeenAt` و تنظیم مشترک `Dashboard:RecentlySeenWithinMinutes` سرور محاسبه می‌شوند؛ `unknownConnection` کنتورهای بدون LastSeen را نشان می‌دهد و این طبقه‌بندی به معنی اتصال TCP زنده نیست. `withAlerts` تعداد کنتورهای دارای حداقل یک پرچم هشدار فعال است. پاسخ `Cache-Control: no-store` دارد. فرانت نباید آستانه را بفرستد.

پاسخ فهرست و جزئیات کنتور `connectionStatus` را با مقادیر `stable`، `unstable` یا `unknown` ارائه می‌کند. فهرست، فیلتر چندانتخابی `connectionStatuses` را با query parameter تکراری می‌پذیرد. آستانه فقط از تنظیم `Dashboard:RecentlySeenWithinMinutes` سرور می‌آید؛ فرانت آن را ارسال نمی‌کند. طبق تصمیم محصول، وضعیت اتصال خارج از V1 است. فرانت در V1 از `connectionStatus` و فیلتر `connectionStatuses` استفاده نکند؛ `lastSeenAt` صرفاً زمان آخرین مشاهده است و نباید به وضعیت زنده یا کیفیت شبکه تعبیر شود.

مقدار پیش‌فرض فعلی در `appsettings.json` برابر ۴۵ دقیقه است و در استقرار با متغیر `Dashboard__RecentlySeenWithinMinutes` قابل override است. پاسخ داشبورد مقدار مؤثر `recentWithinMinutes` را برمی‌گرداند. این تنظیم در نسخهٔ فعلی از پیکربندی استقرار می‌آید و endpoint مدیریتی برای تغییر آن در زمان اجرا وجود ندارد؛ مقدار production باید با cadence واقعی کنتورها تعیین شود.

**محدودیت‌های دادهٔ مرجع فعلی:** `GET /meter-models` فقط مدل‌های فعال و دارای پروتکل پشتیبانی‌شدهٔ الکترومغناطیسی را می‌دهد؛ `GET /communication-modules` فعلاً فقط 2G، 4G و NB-IoT را برمی‌گرداند. استان از کاتالوگ عمومی `GET /locations/provinces` دریافت می‌شود؛ endpoint یا فیلد شهرستان وجود ندارد و شهر متن آزاد است. در backend فعلی موجودیت/endpoint انتخاب Gateway یا DCU وجود ندارد. بنابراین جریان انتخاب Gateway/DCU برای LoRaWAN/MBus تا تعریف مدل و قابلیت واقعی تجهیزات قابل اتصال نیست. برای پشتیبانی از انواع یا پروفایل‌های بیشتر کنتور، مدل پروتکل و capability معتبر لازم است؛ صرف افزودن گزینهٔ نمایشی، پشتیبانی اجرایی ایجاد نمی‌کند.

هنگام ساخت و ویرایش کنتور، `communicationModuleCode` الزامی است و باید از کاتالوگ فعلی انتخاب شود. برای سه ماژول سیم‌کارتی فعلی (`2g`, `4g`, `nb-iot`)، `simPhoneNumber` اجباری و `communicationIccid` اختیاری است. ICCID شناسهٔ سیم‌کارت است، نه شمارهٔ تلفن؛ اگر ارسال شود باید فقط رقم و حداکثر ۳۲ نویسه باشد. کاتالوگ ماژول `requiresSimPhoneNumber` را برای الزام شماره اعلام می‌کند؛ `requiresSimIccid` برای سازگاری باقی مانده و deprecated است. دادهٔ قدیمی می‌تواند همچنان ماژول نداشته باشد، اما API آن را برای ثبت/ویرایش جدید نمی‌پذیرد.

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
- `PUT /api/v2/requests/{id}/cancellation` — لغو idempotent فرمانی که هنوز dispatch نشده است
- `POST /api/v2/meters/{serialNumber}/firmware` — multipart upload
- `GET /api/v2/firmware/{id}`

هر دو endpoint ثبت فرمان هدر `Idempotency-Key` یکتا می‌خواهند. درخواست پذیرفته‌شده `202 Accepted` یعنی فرمان وارد صف شده است؛ به معنی ارسال، اجرا یا موفقیت کنتور نیست. وضعیت نهایی را با `GET /api/v2/requests/{id}` و تاریخچه را از مسیر requests/operations بخوانید. استفادهٔ دوباره از همان کلید با محتوای متفاوت `409 Conflict` می‌دهد.

وضعیت API (`status`) داخلی است. برای نمایش چرخهٔ V1، `Pending` با `sentAt=null` و `attemptCount=0` یعنی `Queued` و با `sentAt` غیرتهی یعنی `Sent`; `Succeeded` همان `Succeeded`، `Failed/Disconnected/DuplicateResponse/SequenceMismatch` به شکل `Failed`، و `Timeout/QueueExpired` به شکل `Timed out` نمایش داده شوند. در حالت `Pending` با تلاش ثبت‌شده ولی بدون `sentAt`، جزئیات `attempts[].outcome` را بخوانید و ارسال قطعی اعلام نکنید. لغو فقط با `PUT /api/v2/requests/{id}/cancellation` و مجوز `commands.write` برای فرمانی ممکن است که هنوز هیچ تلاش/آماده‌سازی/ارسالی ندارد؛ پس از شروع ارسال API با `409 command_already_dispatched` رد می‌کند. تکرار لغو موفق و idempotent است.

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
