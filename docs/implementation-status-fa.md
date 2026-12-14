# وضعیت اجرای نقشه‌راه

## به‌روزرسانی ۱۴۰۵/۰۹/۱۲ — API آمار کارت‌های خلاصه

- بر اساس کارت‌های مشاهده‌شده در دمو، مسیرهای `GET /api/v2/meters/summary`، `GET /api/v2/subscribers/summary` و `GET /api/v2/operating-units/summary` در قرارداد فرانت ثبت شده‌اند. آمار مستقل از فیلتر/صفحه‌بندی جدول، scope دسترسی را رعایت می‌کند و پاسخ موفق `Cache-Control: no-store` دارد.
- مسیر مناطق خروجی تعداد واحدهای فعال، کنتورهای غیرآرشیوی و کنتورهای دارای `LastSeenAt` در آستانه را می‌دهد. «پایدار/اخیراً دیده‌شده» معیار LastSeen است و اتصال TCP زنده را تضمین نمی‌کند.
- WebApi و پروژهٔ E2E build شدند؛ OpenAPI v2 parse و `git diff --check` موفق بود. اجرای E2E در Compose به‌علت توقف مرحلهٔ restore و دسترسی ناپایدار به NuGet کامل نشد؛ نتایج زمان اجرا هنوز تأیید نشده‌اند. این تغییر روی VPS مستقر نشده است.

## به‌روزرسانی ۱۴۰۵/۰۹/۰۱ — تکمیل و استقرار APIهای V1

- آزمون کامل Docker برای کد فعلی موفق بود: Protocol **۱۸۲/۱۸۲**، Infrastructure **۵۹/۵۹** و E2E **۱۴ موفق، ۱ آزمون بار اختیاری skip، صفر شکست**. build API نیز در همان مجموعه موفق شد.
- نسخهٔ `aria-mdm-api:frontend-api-20261122` روی VPS تست جایگزین شد؛ `GET /healthz` و `/readyz` هر دو پاسخ موفق دادند. پاسخ `401` از مسیر محافظت‌شدهٔ `/api/v2/roles` تأیید می‌کند route فعال است و احراز هویت لازم دارد. کانتینر قبلی با image `aria-mdm-api:global-paged-alerts-20261120` متوقف و برای rollback حفظ شده است.
- پیش از تعویض، dump دیتابیس در `/opt/backups/aria-mdm-pre-frontend-api-20261122/` تهیه و archive آن با `pg_restore --list` بررسی شد. backup نگهداری شد.
- سند اجرایی تحویل و OpenAPI v2 برای ورود با نام کاربری، کد ملی یا شماره همراه، سازگاری `username`، نرمال‌سازی ارقام فارسی/عربی و رد امن شناسهٔ مبهم به‌روزرسانی شدند. بستهٔ handoff و Wiki نیز با همین قرارداد همسان می‌شوند.
- این استقرار مخصوص **محیط تست** است. سورس UI بررسی‌شده همچنان mock/localStorage مصرف می‌کند؛ API آمادهٔ اتصال است، اما اتصال واقعی UI و آزمون پذیرش مرورگری هنوز انجام نشده است. تغییر شماره با OTP، کاتالوگ رسمی استان/شهر، وضعیت اتصال و NRW خارج از V1 باقی می‌مانند.

## به‌روزرسانی ۱۴۰۵/۰۸/۰۵ — schema ورودی تنظیمات پروتکل

- روی شاخهٔ `api/v1-command-catalog-schema`، `GET /api/v1/command-catalog` برای هر Object قابل نوشتن schema ورودی شامل نوع، قالب wire، طول، بازه یا enum و اجازهٔ payloadBase64 برمی‌گرداند.
- encoding متنی دیگر ورودی بیش از طول پروتکل را truncate نمی‌کند و ورودی غیر ASCII را رد می‌کند. مقصد سرور نیز باید IPv4 و پورت عددی معتبر باشد؛ همین قواعد در payload خام Base64 نیز اعمال می‌شوند. OpenAPI parse و همهٔ `$ref`ها بررسی شدند.
- E2E **۱/۱ موفق**: schema و طول B055/APN، scope Tenant و رد APN بیش‌ازحدطول و مقصد غیر IPv4. تست‌های Protocol **۲/۲ موفق**: APN ASCII و مقصد IPv4 NUL-padded. Worker و Test Runner بدون هشدار build شدند.
- این تغییر فرم را برای Objectهای شناخته‌شدهٔ پروتکل الکترومغناطیسی پوشش می‌دهد؛ به معنی پشتیبانی از پروتکل اولتراسونیک یا نگاشت capability بین انواع کنتور نیست.

## به‌روزرسانی ۱۴۰۵/۰۸/۰۵ — تاریخچهٔ عملیات کنتور

- روی شاخهٔ `api/v1-operation-history` مسیر `GET /api/v1/meters/{serialNumber}/operations` با صفحه‌بندی، فیلتر وضعیت و بازهٔ زمانی اضافه شد. پاسخ خلاصهٔ نتیجه، زمان‌های ثبت/ارسال/پاسخ، تعداد تلاش و نام درخواست‌کننده را می‌دهد؛ payload خام فرمان در این مسیر برگردانده نمی‌شود. مسیر قدیمی `/requests` حفظ شده است.
- درخواست‌های جدیدی که از نشست کاربر ثبت می‌شوند نام درخواست‌کننده را روی command log snapshot می‌کنند. migration نسخه‌دار `20261027140000_AddCommandRequester` ستون و index تاریخچه را اضافه می‌کند؛ عملیات قدیمی `requestedBy=null` دارند.
- PostgreSQL integration **۱/۱ موفق**: migration و ثبت نام درخواست‌کننده. E2E **۱/۱ موفق**: فهرست تاریخچه، page، فیلتر، scope Tenant/واحد، خلاصهٔ داشبورد و رد دسترسی به کنتور خارجی.
- Compose و volumeهای آزمایش حذف شدند؛ VPS و دیتابیس عملیاتی استفاده نشدند.

## به‌روزرسانی ۱۴۰۵/۰۸/۰۵ — داشبورد API

- روی شاخهٔ `api/v1-dashboard` مسیر `/api/v1/dashboard` و alias سازگار `/api/dashboard` اضافه شد: تعداد کنتورها در scope، شمار meterهای اخیراً دیده‌شده با آستانهٔ اجباری، شمار پرچم‌های هشدار فعال، نمودار مصرف ساعتی/روزانه/ماهانه، ده هشدار اخیر و ده عملیات اخیر.
- `recentlySeenMeters` بر مبنای `LastSeenAt` است و اتصال TCP فعال را ادعا نمی‌کند. بازهٔ نمودار اجباری است؛ سقف hourly برابر ۳۱ روز، daily برابر ۳۶۶ روز و monthly برابر ۱۰ سال است. عملیات اخیر payload فرمان را افشا نمی‌کند.
- آزمون E2E در Compose اختصاصی PostgreSQL 17/Worker **۱/۱ موفق** شد: شمارش meter و هشدار، LastSeen با threshold صریح، مصرف ساعتی/روزانه/ماهانه، هشدار اخیر، عملیات اخیر، محدودیت Tenant/واحد و رد پارامتر نامعتبر. Worker و Test Runner با .NET 10 build شدند.
- YAML قرارداد OpenAPI parse و هر ۱۱۴ `$ref` بررسی شد. کانتینرها، شبکه و volumeهای موقت آزمون پس از اجرا حذف شدند؛ VPS و دیتابیس عملیاتی استفاده نشد.

## به‌روزرسانی ۱۴۰۵/۰۸/۰۵ — تکمیل تاریخچهٔ چرخهٔ هشدار

- روی شاخهٔ `api/v1-alert-history`، تغییر وضعیت همهٔ پرچم‌های هشدار B070 در ingestion ثبت می‌شود؛ هم فعال‌شدن و هم رفع‌شدن. شناسه‌های transitionهای قبلی MeterRemoved و LowBattery حفظ شده‌اند تا replay همان گزارش همچنان idempotent باشد.
- endpoint `/api/v1/meters/{serial}/alarms` همان تاریخچه را با `isActive` صفحه‌بندی‌شده برمی‌گرداند؛ توضیح OpenAPI و نقشه‌راه با این رفتار هم‌سو شد. `ExternalPowerConnected` اطلاعات منبع تغذیه است و به‌عنوان هشدار ثبت نمی‌شود.
- تست PostgreSQL integration توسعه یافت تا چرخهٔ فعال ← رفع ← فعال برای MeterRemoved و LowBattery و idempotency replay را بررسی کند. اجرای تست هنوز در همین گام انجام می‌شود.

## به‌روزرسانی ۱۴۰۵/۰۸/۰۵ — پایش، مصرف و هشدار کنتور

- روی شاخهٔ مستقل `api/v1-meter-monitoring`، مسیرهای `/api/v1/meters/{serial}/monitoring`, `telemetry`, `usage`, `alarms` و `events` افزوده شدند؛ aliasهای `/api` نیز برای سازگاری موجودند.
- monitoring پاسخ snapshot کنتور، آخرین telemetry، آخرین freeze روزانه و هشدارهای فعال را می‌دهد. تاریخچهٔ telemetry و همهٔ فهرست‌ها صفحه‌بندی دارند؛ usage از aggregationهای موجود ساعتی/روزانه/ماهانه را می‌خواند. واحد cumulative/usage مترمکعب و flow مترمکعب بر ساعت است.
- queryهای `from` و `to` باید ISO 8601 با offset/UTC باشند. aggregationهای فعلی در UTC محاسبه شده‌اند و API همان را نشان می‌دهد. API مقدار `online` حدس نمی‌زند چون آستانهٔ اتصال هنوز تعریف نشده است. timestampهای جدید و پاسخ‌های meter نیز رشتهٔ ISO 8601 هستند.
- OpenAPI در `docs/openapi.yaml` با مسیرها، queryها، مدل‌ها و محدودیت‌های شناخته‌شده به‌روز شد.
- آزمون E2E در Compose اختصاصی PostgreSQL 17/Worker **۱/۱ موفق**: جست‌وجو و ثبت کنتور، ISO timestamps، telemetry، تجمیع سه‌گانهٔ مصرف، snapshot و تاریخچهٔ هشدار، رویداد، دسترسی نقش TenantReader به کنتور خود و 404 برای Tenant دیگر. Build Worker و E2E بدون هشدار/خطا.
- کانتینرها و volumeهای مختص آزمون حذف شدند؛ VPS و دیتابیس عملیاتی استفاده نشدند.
- **محدودیت باز در آن گام:** هنگام ثبت این بخش، تاریخچه فقط بعضی فعال‌شدن‌ها را ثبت می‌کرد. این مورد در شاخهٔ `api/v1-alert-history` در حال تکمیل است. تعیین threshold آنلاین، داشبورد تجمیعی، تنظیمات و داده‌های مرجع نوع/capability/Gateway/DCU نیز باقی است. Mizito هنوز به‌روزرسانی نشده؛ اتصال Chrome برقرار نشد.

## به‌روزرسانی ۱۴۰۵/۰۸/۰۵ — پایهٔ API مدیریت کنتور

- شاخهٔ `api/v1-meter-management` از شاخهٔ مشترکان/واحدهای عملیاتی ادامه یافت؛ تغییرهای نامرتبط قبلی در working tree دست‌نخورده ماندند.
- مسیرهای `/api/v1/meters` و سازگار `/api/meters` ثبت کنتور با سریال BCD یک تا ۳۴ رقم را برای Tenant فعال فراهم می‌کنند. این ثبت با handshake فعلی سازگار است: handshake فقط سریال‌های ثبت‌شده را می‌پذیرد.
- فهرست کنتورها صفحه‌بندی، شمارش کل، جست‌وجوی سریال، فیلتر وضعیت/واحد و مرتب‌سازی مجاز بر اساس سریال، وضعیت یا آخرین ارتباط دارد. جزئیات پایه و به‌روزرسانی انتساب واحد/اشتراک/نشانی و مختصات نصب نیز اضافه شد.
- انتساب، Tenant واحد و اشتراک را سازگار نگه می‌دارد؛ واحد/اشتراک باید در دسترس و فعال باشند، مختصات باید جفت و معتبر باشند، و محدودهٔ Tenant/واحد برای فهرست، جزئیات، ثبت و mutation اعمال می‌شود. تغییر ثبت و انتساب در `ApiAudit` ثبت می‌شود.
- build Worker و E2E با ۰ هشدار و ۰ خطا انجام شد. `MeterApiTests` روی Worker و PostgreSQL 17 در Compose ایزوله محلی **۱/۱ موفق** بود: ثبت، سریال تکراری، صفحه‌بندی/جست‌وجو، اعتبار مختصات و جداسازی Tenant.
- کانتینرها، شبکه و volumeهای ویژهٔ همین آزمون پس از اجرا حذف شدند. هیچ VPS یا دیتابیس عملیاتی استفاده نشد.
- این یادداشت وضعیت تاریخی inventory است؛ مدل پایهٔ نوع/فناوری/پروفایل در به‌روزرسانی ۲۷ اکتبر ۲۰۲۶ در ادامه افزوده شده است. قابلیت‌های تأییدشده، ماژول ارتباطی، Gateway/DCU و سیم‌کارت هنوز در مدل عملیاتی کامل نیستند.

## به‌روزرسانی ۱۴۰۵/۰۸/۰۵ — مشترکان و ساختار واحدهای عملیاتی

- شاخهٔ مستقل `api/v1-subscribers-hierarchy` ایجاد شد و تغییرات قبلی حفظ شدند.
- مدل و migration نسخه‌دار برای `operating_units`، `subscribers`، `subscriptions` و عضویت کاربر در واحدها اضافه شد؛ کنتور هم اکنون می‌تواند به واحد و اشتراک متصل شود.
- مسیرهای نسخه‌دار `/api/v1/operating-units` و `/api/v1/subscribers` به همراه مسیرهای بدون نسخهٔ سازگار اضافه شدند. امکانات شامل درخت واحدها، ثبت GeoJSON Polygon، چرخهٔ والد، رابط واحد، جست‌وجوی مشترک، اشتراک‌ها و آرشیو است.
- هویت جاری، عضویت‌های واحدی و هدر `X-Operating-Unit-Id` در scope اعمال می‌شوند. عضویت والد، فرزندان را پوشش می‌دهد و واحد خواهر یا Tenant دیگر قابل مشاهده نیست.
- اعتبارسنجی محلی: build Worker و E2E هر دو با ۰ هشدار و ۰ خطا؛ migration PostgreSQL با ۲۵ جدول و ۳۰ کلید خارجی؛ کل تست Infrastructure/PostgreSQL برابر ۲۷ موفق؛ آزمون E2E جدید مشترکان/واحدها ۱ موفق.
- اجرای آزمون‌ها در شبکهٔ خصوصی Docker و PostgreSQL موقت انجام شد و هیچ VPS یا دیتابیس عملیاتی درگیر نبود. ثبت Mizito به‌دلیل قطع بودن اتصال Chrome هنوز انجام نشده است.


## به‌روزرسانی ۱۴۰۵/۰۸/۰۴ — هویت کاربر جاری و آزمون محلی API

- مسیرهای `/api/auth/me` و `/api/v1/auth/me` برای نشست Bearer معتبر اضافه شدند. پاسخ شامل شناسه و نام کاربر، نقش، Tenant و زمان انقضای نشست است؛ API key برای این endpoint هویت کاربری محسوب نمی‌شود.
- قرارداد OpenAPI و E2E برای هویت جاری، نقش و Tenant به‌روز شد. آزمون همان چرخه، اولین ورود مدیر bootstrap را هم پوشش داد.
- آزمون E2E ابتدا ایراد اولین ورود bootstrap را آشکار کرد: حساب tenant ساخته می‌شد ولی Tenant navigation در همان درخواست ورود بارگذاری نشده بود. بارگذاری Tenant به ساخت حساب اضافه شد و آزمون پس از اصلاح موفق شد.
- اعتبارسنجی نهایی در شبکهٔ خصوصی Docker و PostgreSQL تازه با volume مستقل انجام شد: build Worker **۰ هشدار و ۰ خطا**؛ E2E **۶ موفق، ۰ ناموفق، ۱ آزمون بار اختیاری skip**. سناریوهای API، tenant، TCP و retry را اجرا کرد.
- این اجرای محلی به VPS و دیتابیس عملیاتی وصل نشد. تغییر در Mizito هنوز ثبت نشده است.

## به‌روزرسانی ۱۴۰۵/۰۸/۰۴ — تست API و جداسازی Tenant در VPS ایزوله

- ورود مدیر سیستم، ساخت و ورود کاربر موقت، خواندن فهرست کاربران و غیرفعال‌سازی کاربر تست شد. پس از غیرفعال‌سازی، نشست قبلی و ورود مجدد با 401 رد شدند.
- نقش‌های `TenantReader` و `TenantOperator` فهرست چهار کنتور Tenant را خواندند؛ دسترسی آن‌ها به مدیریت کاربران با 403 رد شد. نشست‌هایشان پس از غیرفعال‌سازی نیز باطل شد.
- برای آزمون جداسازی، کنتور `998800000004` موقتاً به Tenant آزمایشی منتقل شد. حساب Tenant اول دقیقاً سه کنتور و حساب Tenant دوم یک کنتور دید؛ مشاهدهٔ کنتور Tenant دیگر با 404 رد شد. مشاهدهٔ کنتورهای خودی با 200 موفق بود.
- پاک‌سازی تأیید شد: دو کاربر آزمایشی و Tenant موقت حذف شدند و هر چهار کنتور به `e2e-tenant` بازگشتند.
- این تست API و مجوز Tenant را پوشش می‌دهد؛ مجوز منطقه‌ای، endpointهای مشترکین/مناطق، مصرف/هشدار و داشبورد هنوز پیاده‌سازی یا در VPS تأیید نشده‌اند. جزئیات و ترتیب توسعه در بخش «مرحلهٔ هفت-ب — WebAPI نسخهٔ اول پنل بهره‌برداری» ثبت شده است.
- این نتیجه از فرمان‌ها و خروجی‌هایی است که کاربر از VPS ایزوله ارائه کرد؛ عامل در این به‌روزرسانی اتصال مستقیمی به VPS برقرار نکرد.

## به‌روزرسانی ۱۴۰۵/۰۸/۰۲ — API و مدیریت کاربران

- مدل دیتابیسی کاربر و نشست اضافه شد؛ گذرواژه با `PasswordHasher` ذخیره می‌شود و فقط hash توکن نشست در دیتابیس می‌ماند. نشست‌ها تاریخ انقضا و لغو دارند.
- مدیر اولیه از `Auth__InitialUsername` و `Auth__InitialPassword` در اولین ورود موفق ساخته می‌شود. این حساب به‌طور پیش‌فرض `SystemAdministrator` است؛ اگر نقش دیگری تنظیم شود، وجود `Api__AdminApiKey` برای جلوگیری از قفل‌شدن مدیریت الزامی است.
- API نسخه‌دار مدیریت کاربران شامل فهرست صفحه‌بندی‌شده، ایجاد، تغییر نقش/tenant/وضعیت، بازنشانی گذرواژه، تغییر گذرواژهٔ خود و خروج/لغو نشست است. محدودیت tenant و آخرین مدیر سیستم کنترل می‌شود؛ نشست‌های کاربر پس از تغییر دسترسی/گذرواژه لغو می‌شوند.
- ورود به ۱۰ تلاش در هر ۵ دقیقه برای هر IP محدود شده است. تغییرات مدیریت کاربر و احراز هویت در audit ثبت می‌شوند. قرارداد OpenAPI و Compose برای bootstrap مدیر هم‌گام شده‌اند.
- تست E2E چرخهٔ ایجاد کاربر، جلوگیری از نام تکراری، ورود با حساب دیتابیسی، رد دسترسی نقش نامجاز، reset گذرواژه، ابطال نشست و غیرفعال‌سازی حساب اضافه شد.
- Compose با `--build` به‌علت `connection reset by peer` از `mcr.microsoft.com` نتوانست imageهای پایه را تازه دریافت کند. برای به‌روزرسانی همان محیط تست قبلی، Worker از سورس فعلی publish و image محلی `water-meter-server:test-local-updated` از runtime image cache‌شده ساخته شد؛ test-runner image موجود هم با سورس تازه و NuGet cache اجرا شد.
- روی همان volume دیتابیس تست، migration کاربران/نشست‌ها اعمال و readiness تأیید شد. نتیجهٔ تازه: Protocol **۱۷۵/۱۷۵**، Infrastructure/PostgreSQL **۳۴/۳۴**، E2E **۶ موفق، ۰ ناموفق، ۱ تست بار اختیاری skip**. E2E چرخهٔ ساخت کاربر دیتابیسی، login، role/tenant، reset رمز و لغو session را پوشش می‌دهد.
- Worker و PostgreSQL محیط تست پس از اجرا روشن مانده‌اند: API روی `127.0.0.1:25080`، TCP روی `127.0.0.1:25502` و PostgreSQL روی `127.0.0.1:55432`. این همان محیط Docker محلی است و از اینترنت/VPS در دسترس نیست. image از runtime پایهٔ cache‌شده ساخته شده، نه با build استانداردِ SDK base تازه.
- هیچ تغییری روی VPS یا دیتابیس عملیاتی انجام نشده است؛ volumeهای تست پاک یا reset نشدند.

آخرین بررسی کلی: ۱۴۰۵/۰۸/۰۲ (۲۴ اکتبر ۲۰۲۶). جزئیات اجراهای تاریخی زیر با تاریخ ثبت‌شدهٔ خودشان معتبرند.

## وضعیت محیط و مخزن

- مخزن روی شاخهٔ محلی `roadmap/stage-5-6-completion` است. تغییرات `.deploy/*` در working tree باقی مانده‌اند و در commitهای این مرحله وارد نشده‌اند.
- هیچ شاخه‌ای push نشده و هیچ تغییری روی VPS یا دیتابیس عملیاتی انجام نشده است.
- .NET SDK نسخهٔ `10.0.112` و Docker Engine نسخهٔ `29.8.2` در ترمینال کاربر تأیید شدند. داخل اجرای محدود workspace نیز SDK قابل اجرا بود؛ برای ارتباط با daemon و socket آزمون، دسترسی محدود محیط لازم بود.
- `docker compose --env-file /dev/null -f docker-compose.yml config` با مقادیر آزمایشی محلی معتبر بود. هیچ فایل env یا مقدار محرمانه‌ای خوانده یا چاپ نشد.
- هیچ اتصال یا تغییری روی VPS یا دیتابیس عملیاتی انجام نشد.

- round-trip مستند backup/restore در PostgreSQL 17 موقت و بدون volume پایدار تأیید شد: dump از جدول synthetic گرفته و در DB تازه restore شد؛ ردیف بازیابی‌شده با مقدار مبدأ برابر بود. کانتینر و فایل dump پس از بررسی حذف شدند. این آزمون، backup هماهنگ firmware/spool یا روی DB عملیاتی را پوشش نمی‌دهد.

## مرحلهٔ ۱۰ — مستندات وضعیت و runbook محلی

- README فارسی‌محور برای پیش‌نیازها، build/test محلی، Compose عادی و آزمون بار disposable اضافه شد؛ هشدار reset فقط به volumeهای test project محدود است.
- دیاگرام معماری جاری و سند آمادگی عملیات اضافه شدند؛ migrationهای واقعی، health/metrics، محدودیت‌های backup، audit و کارهای باز را مطابق کد شرح می‌دهند.
- DOCKER.md ترتیب backup پیش از توقف سرویس را اصلاح می‌کند و restore را صریحاً به PostgreSQL تازه و خالی محدود می‌کند.
- راهنمای توسعه، ادعای قدیمی `EnsureCreatedAsync` را اصلاح کرده و زمان بازبینی را به ۱۵ اکتبر ۲۰۲۶ رسانده است.
- `/readyz` به‌عنوان probe اتصال DB با مهلت دوثانیه‌ای اضافه شد؛ E2E پاسخ سالم را assert می‌کند و fault check در Compose نشان داد با DB متوقف `/readyz=503` و `/healthz=200`، و پس از بازیابی DB مقدار `/readyz=200` است. هر دو پاسخ فاقد جزئیات credential هستند.

## راستی‌آزمایی پس از نصب ابزارها

- اجرای Compose در ۱۵ اکتبر ۲۰۲۶ پس از افزودن تست spool پُر: Protocol **۱۵۹/۱۵۹**، Infrastructure/PostgreSQL **۲۰/۲۰** و E2E **۵/۵** موفق؛ load اختیاری **۱ skip**. اجرای مستقیم VSTest روی میزبان به‌علت محدودیت socket sandbox اجرا نشد؛ Compose کانتینری موفق شد.
- پس از افزودن تست چنداتصالی TCP، کل Protocol روی میزبان با مجوز loopback **۱۶۰/۱۶۰** سبز شد. اجرای هدفمند pause/resume چهار اتصال را در **۰٫۹۵s** گذراند.

- اجرای کامل Compose پس از افزودن quarantine و metric assertions در ۱۵ اکتبر ۲۰۲۶: Protocol **۱۶۲/۱۶۲**، Infrastructure/PostgreSQL **۲۲/۲۲** و E2E **۶ موفق، ۱ اختیاری skip**؛ این نتیجه تاریخی است. اجرای کامل‌تر و جدیدتر در همان تاریخ در بخش «خروجی‌های معتبر و باز» ثبت شده است. کانتینرهای Worker و PostgreSQL فقط در Compose تست اجرا شدند و در پایان متوقف شدند؛ volumeهای تست حفظ شدند.
- پس از افزایش پوشش بردارهای رسمی، اجرای کامل Protocol روی میزبان در ۱۵ اکتبر ۲۰۲۶ **۱۶۴/۱۶۴** موفق شد. این اجرای Protocol-only است؛ نتیجهٔ Compose کامل بعدی در بخش «خروجی‌های معتبر و باز» ثبت شده است.
- `dotnet build WaterMeterServer.WorkerService/WorkerService.csproj --no-restore -m:1 -nodeReuse:false`: آخرین اجرای محلی موفق، ۰ هشدار و ۰ خطا.
- اصلاح زمان‌بندی فرمان: `SentAt` فقط بعد از flush موفق TCP تغییر می‌کند؛ worker تلاش `Prepared` زنده را timeout نمی‌کند و `Prepared` به‌جامانده از process قبلی را `WriteFailedUnknown` می‌کند. read ناموفق بعد از ۳۰ ثانیه از `PreparedAt` قابل retry است؛ پاسخ API، `NextActionAt` را با آخرین attempt محاسبه می‌کند. آزمون PostgreSQL بازیابی attempt قدیمی این رفتار را بررسی می‌کند. اجرای کامل Compose در ۱۵ اکتبر ۲۰۲۶: Protocol **۱۶۰/۱۶۰**، Infrastructure/PostgreSQL **۲۲/۲۲**، E2E **۶/۶** و load اختیاری **۱ skip**؛ buildهای Worker و E2E بدون warning/error.
- `dotnet test WaterMeterServer.Protocol.Tests/WaterMeterServer.Protocol.Tests.csproj --no-restore -m:1 -nodeReuse:false`: در ۱۵ اکتبر ۲۰۲۶ اجرای تازه داخل کانتینر **۱۵۸/۱۵۸** موفق شد. اجرای مستقیم روی میزبان به‌دلیل محدودیت sandbox در بازکردن socketهای VSTest متوقف شد؛ اجرای کانتینری تست‌های TCP را پوشش داد.
- `dotnet test WaterMeterServer.Infrastructure.Tests/WaterMeterServer.Infrastructure.Tests.csproj --no-restore -m:1 -nodeReuse:false`: آخرین اجرای Docker محلی روی PostgreSQL 17، ۱۳ تست موفق و بدون شکست.
- `dotnet build WaterMeterServer.slnx --no-restore` در Linux با وجود پروژهٔ `net10.0-windows` موفق شد: **۰ هشدار و ۰ خطا**، شامل build شدن `WaterMeterServer.FotaClient`. property شرطی `EnableWindowsTargeting` در پروژه فعال است؛ این فقط cross-build را ممکن می‌کند و اجرای برنامه همچنان به Windows نیاز دارد.
- سرویس PostgreSQL 17 در Compose تست پس از اجرای آزمون‌ها متوقف شد؛ volume تست حفظ شده است.
- `git diff --check`: موفق.

## مرحلهٔ استخراج قرارداد پروتکل

- ماتریس اولیه در `docs/protocol-contract-matrix-fa.md` ثبت شد: قالب فریم و handshake، AES/CRC، offsetهای `70F2H`، اشیای گزارش/رکورد و موارد FOTA، با پیوند به صفحه/جدول مرجع و تست‌های موجود.
- تعارض‌های مهم مستند شد: payload `70F2H` برابر ۵۰ در Word در برابر ۴۹ در Excel/vector؛ فیلد remaining برابر ۵ در Word در برابر زیرشناسهٔ ۴‌بایتی Excel؛ طول چاپ‌شدهٔ `B06BH` در برابر جمع اجزای ۲۵‌بایتی؛ مجوزهای `0067H`, `70F4H`, `70F5H`؛ و پاسخ ID ناشناخته در read/write/record.
- fixtureهای رسمی B.1 درخواست/پاسخ handshake، B.2.1 گزارش و B.2.2.1/.2 درخواست/پاسخ read اکنون کل plaintext رمزگشایی‌شده را دقیق assert می‌کنند؛ اجرای هدفمند این بردارها **۵/۵** سبز شد. در استخراج ساختاری Word، رشتهٔ plaintext چاپی بردارهای handshake و گزارش با plaintext حاصل از ciphertext در چند بایت صفر اختلاف دارد؛ تست ciphertext+CRC+AES را مبنا می‌گیرد و این اختلاف در ماتریس ثبت شده است. ناسازگاری طول 49 بایتی 70F2 و شکاف fixtureهای write/record/FOTA همچنان بازند.
- رندر دیداری DOCX به‌علت مسیر runtime Snap LibreOffice ممکن نشد؛ استخراج ساختاری متن و جدول‌های DOCX و مقادیر Excel انجام شد. این محدودیت در ماتریس اعلام شده است.
- مرحلهٔ قرارداد هنوز برای خروج کامل نیست: تعیین سیاست موارد مبهم و fixtureهای رسمی/مستقل باقی است.

## مرحلهٔ parser و پاسخ رکورد

- `TelemetryParser` اکنون payload دقیق ۵۰‌بایتی `70F2H` را می‌پذیرد، offsetهای فیلدهای انتهایی را یک بایت جابه‌جا کرد، مقدار باقی‌مانده را پنج‌بایتی خواند و BCD نامعتبر را رد می‌کند.
- `TerminalEventParser.Parse70EE` هر ۱۰ رکورد ۹‌بایتی را مستقل parse می‌کند؛ timestamp نامعتبر رد می‌شود و dispatcher زمان فعلی را جایگزین timestamp خراب نمی‌کند.
- `DailyFrozenPayloadParser.ParseB05C` دو مقدار unsigned پنج‌بایتی را با طول دقیق می‌خواند؛ `AlarmStatusPayloadParser.ParseB070` بیت‌های وضعیت را به‌صورت آزمون‌پذیر map می‌کند و هر دو در dispatcher استفاده می‌شوند.
- قواعد صریح `70DAH` به پروتکل منتقل شد: فقط payload یک‌بایتی با مقدار ۰، ۱ یا ۲؛ API همین قاعده را روی مقدار معمولی و Base64 اعمال می‌کند.
- `FrameDispatcher` برای `70F2H` فقط طول ۵۰ را parse می‌کند و طول دیگر را log و نادیده می‌گیرد.
- آزمون `DispatcherIgnores70F2ObjectWithInvalidPayloadLength` طول‌های ۴۹ و ۵۱ بایتی را در قاب گزارش با framing معتبر به dispatcher می‌دهد و تأیید می‌کند هیچ فایل تله‌متری spool نمی‌شود؛ در ۱۵ اکتبر ۲۰۲۶ کل Protocol **۱۴۰/۱۴۰** سبز شد.
- `RecordPayloadParser` و `RecordResponseParser` رکورد `B06BH` و `B033H` تا `B036H` را parse می‌کنند؛ پاسخ `07H/08H` با object ID در offset ۱۱، count در ۱۳ و داده از offset ۱۴ بررسی می‌شود. طول ناقص/اضافی و BCD نامعتبر رد می‌شود.
- parserهای `B033H/B034H` سال/ماه BCD و ۳۱ مقدار unsigned هشت‌بایتی BE با واحد L را می‌خوانند؛ `B035H/B036H` سال BCD و ۱۲ مقدار مشابه را می‌خوانند. سیاست پیاده‌سازی برای `YY` برابر `2000+YY` است. Dispatcher payload خام را نگه می‌دارد و `RecordTime` را برای رکورد روزانه ابتدای ماه و رکورد ماهانه ابتدای سال قرار می‌دهد. آزمون‌های `ParseDailyPeriodRecord_*`, `ParseMonthlyPeriodRecord_*` و `DispatcherStoresValidPeriodRecordsAndCompletesRecordCommand` مقدارها، BCD نامعتبر، طول ناقص، metadata و ذخیرهٔ PostgreSQL را می‌سنجند.
- آزمون framing شامل partial، coalesced، noise prefix، CRC، Tail، PKCS#7 و CRC fixture؛ plus map تله‌متری، BCD و پاسخ رکورد است.
- آزمون قطعی `TryParse_DoesNotThrowForDeterministicRandomFramesWithValidCrc` دو هزار قاب محدود با ciphertext تصادفی و CRC بازساخته‌شده را به parser می‌دهد؛ اجرای کامل Protocol پس از افزودن آزمون B064 در ۱۵ اکتبر ۲۰۲۶ (**۱۷۱/۱۷۱**) موفق شد. این آزمون یک fuzz smoke test محدود است و جای fuzzing طولانی یا پوشش معنایی function codeها را نمی‌گیرد.
- `MeterIdentificationPayloadParser.ParseB064` payload شش‌بایتی BCD را به ۱۲ رقم متنی تبدیل می‌کند و طول/رقم نامعتبر را رد می‌کند. dispatcher اکنون B064 معتبر را پیش از ACK در `DurableTelemetryReportBuffer` قرار می‌دهد و worker آن را به‌صورت `IdentificationReport` با `ReportId` در `alarm_status_logs` persist می‌کند؛ شناسه برای تطبیق با شمارهٔ handshake استفاده نمی‌شود، چون رابطهٔ آن‌ها از مرجع قطعی نشده است.
- آزمون socket `TcpServer_HandlesFragmentedHandshakeAndCoalescedRetryOnSameConnection`، handshake را در دو قطعه می‌فرستد و باقی‌مانده به‌همراه تکرار handshake را در یک write ترکیب می‌کند؛ دو پاسخ با SID یکسان و socket باز بررسی می‌شوند. این تغییر روی Compose test-only با Protocol ۱۳۰/۱۳۰، Infrastructure ۱۳/۱۳ و E2E ۲/۲ موفق اعتبارسنجی شد؛ load تست عمداً skip ماند.
- `FrameParser` اکنون به‌طور آزمون‌شده type، version و Control Domain بیرونی نامعتبر را رد می‌کند.
- `FrameDispatcher` فقط گزارش `ControlReporting=01` را از کنتور پردازش می‌کند؛ مقادیر server-to-terminal یعنی `02` و `05` رد می‌شوند و MID/frame number ورودی یا state مصرف نمی‌شود. `FrameDispatcher_RejectsServerToTerminalControlCodesFromMeter` این مرز را می‌آزماید؛ fixture دوام فریم نیز به Control ورودی درست اصلاح شد.
- نتیجهٔ تاریخی آن نوبت ۴۱ تست بود؛ راستی‌آزمایی تجمیعی جدید در انتهای مرحلهٔ سه آمده است. پروژهٔ تست NodaTime را با نسخهٔ 3.3.3 هم‌تراز کرده است. هشدار nullable موجود CS8618 برای `ConnectionContext.Device` در compile کامل قبلی دیده شد.
- صف فرمان‌های record (`07H`/`08H`) اکنون در هر پاسخ فقط یک فرمان برمی‌گزیند تا پاسخ رکورد به چند فرمان هم‌شماره نسبت داده نشود؛ سایر function codeها همچنان می‌توانند دسته‌ای ارسال شوند.
- پاسخ فرمان اکنون باید با Function Code درخواست متناظر باشد؛ پاسخ‌های مثبت 84/85/87/88 و پاسخ‌های منفی رکورد C7/C8 فقط برای درخواست متناظر پذیرفته می‌شوند. Function Code نامرتبط پیش از ثبت پاسخ یا تغییر وضعیت فرمان نادیده گرفته می‌شود و نگاشت آن تست واحد دارد.
- `CommandRetryPolicy` چهار ارسال کل و فاصلهٔ ۳۰ ثانیه‌ای را تعریف می‌کند. فرمان‌های خواندن 04/07/08 روی همان اتصال زنده زمان‌بندی و تکرار می‌شوند؛ هر attempt جداگانه ذخیره می‌شود و E2E session و REQID ثابت را در retry دوم تأیید کرد. پس از سقف تلاش، worker وضعیت Timeout را ثبت می‌کند؛ write خودکار تکرار نمی‌شود و نتیجهٔ ارسال نامعلوم می‌ماند. فرمان صف‌شده‌ای که تا ۱۰ دقیقه ارسال نشود با `QueueExpired` نهایی می‌شود.
- `DeviceCommandLog.Revision` به‌عنوان concurrency token افزایشی محافظت می‌کند؛ `WaterMeterDbContext.SaveChanges` آن را زیاد می‌کند تا timeout و پاسخ رقیب نتوانند تغییر یکدیگر را بی‌صدا بازنویسی کنند. آزمون دو DbContext روی PostgreSQL تأیید می‌کند writer قدیمی `DbUpdateConcurrencyException` می‌گیرد.
- مرحلهٔ parser هنوز کامل نیست: بردار مستقل read/write و همهٔ پاسخ‌های منفی، framing directions، unknown Data ID و continuation رکوردها باید بررسی شوند.

## مرحلهٔ سه — نشست‌ها و اتصال TCP (پیشرفت جزئی)

- مسیر transport اکنون علاوه بر تطبیق SID با context اتصال، SID را در `ISessionManager` نیز اعتبارسنجی می‌کند؛ در نتیجه context قدیمی بعد از جایگزینی نشست مجاز به پردازش فریم نیست.
- mutation ساخت/حذف SID در `SessionManager` زیر قفل کوتاه سراسری اتمیک است؛ جدا از آن، کل مسیر handshake برای همان serial با قفل async per-meter Singleton سریال می‌شود و handshakeهای meterهای متفاوت منتظر هم نمی‌مانند.
- بنا به خواستهٔ کاربر، `SessionManager` (که در DI از قبل Singleton است) اکنون قفل async اختصاصی هر serial دارد؛ کل مسیر handshake همان meter، شامل بازیابی دستگاه و ثبت SID جدید، زیر همین قفل اجرا می‌شود و handshakeهای meterهای مختلف مستقل می‌مانند. قفل keyed با reference count فقط تا وقتی holder یا waiter دارد نگه داشته می‌شود و پس از خروج آخرین درخواست حذف می‌شود؛ آزمون ۱۰۰۰ serial متوالی نبود entry باقی‌مانده را تأیید می‌کند.
- ثبت اتصال فعال کنار SID در Singleton انجام می‌شود؛ ساخت SID جدید توکن اتصال قبلی همان serial را لغو می‌کند. پاک‌سازی اتصال قدیمی فقط وقتی نشست همان SID هنوز فعال است آن را حذف می‌کند.
- `TcpServer` اکنون taskهای اتصال را track می‌کند، cancellation مربوط به shutdown/جایگزینی نشست را به PipeReader/PipeWriter منتقل می‌کند، pipeها را کامل می‌کند و هنگام توقف listener تا بسته‌شدن taskهای ثبت‌شده صبر می‌کند.
- سقف اتصال و idle timeout قابل تنظیم اضافه شد؛ پیش‌فرض `TcpServer:MaxConnections=1000` و `TcpServer:IdleTimeoutSeconds=300` است. وقتی ظرفیت پر شود socket جدید پیش از ساخت task رد می‌شود؛ idle timeout در هر انتظار خواندن اعمال می‌شود. تنظیم‌ها در appsettings و هر دو Compose از env پشتیبانی می‌کنند.
- حداکثر طول فریم parser از `Protocol:MaxFrameLengthBytes` خوانده می‌شود (پیش‌فرض ۴۰۹۶، بازهٔ تنظیم ۲۵۶ تا ۶۵۵۳۵) و طول بالاتر از سقف پیش از دریافت payload رد می‌شود. اندازهٔ هر قطعهٔ خواندن با `TcpServer:ReadBufferBytes` (پیش‌فرض ۴۰۹۶) و سقف بافر Pipe ورودی با `TcpServer:MaxBufferedBytes` (پیش‌فرض ۶۵۵۳۶، حداکثر ۸ MiB) تنظیم می‌شود. سقف باید حداقل برابر بیشینهٔ فریم به‌علاوهٔ یک قطعهٔ خواندن باشد. Pipe با pause/resume threshold صریح کار می‌کند و یک consumer ترتیبی backpressure را تا socket منتقل می‌کند.
- `ConnectionContext.ResetForNewSession` شمارندهٔ درخواست، شمارهٔ فریم سرور، duplicate marker و پاسخ cache‌شده را در نشست تازه پاک می‌کند.
- آزمون‌های unit قفل per-meter، هم‌زمانی SID و reset نشست را پوشش می‌دهند. آزمون‌های dispatcher نیز فریم SID قدیمی، replay پاسخ duplicate در همان نشست و رد MID/frame number عقب‌رفته یا جهشی را بررسی می‌کنند. تصمیم کاربر برای MID این است که فقط MID دقیقاً بعدی پذیرفته شود؛ کد و آزمون‌ها همین سیاست را اعمال می‌کنند.
- قفل keyed قبلی به‌ازای هر serial یک `SemaphoreSlim` را تا عمر Singleton نگه می‌داشت؛ قفل اکنون reference-counted است و پس از خروج آخرین holder/waiter حذف می‌شود. آزمون ۱۰۰۰ serial متوالی تعداد entryهای باقی‌مانده را صفر می‌سنجد؛ آزمون‌های هدفمند SessionManager **۶/۶** و کل Protocol **۱۷۲/۱۷۲** در ۱۵ اکتبر ۲۰۲۶ سبز شدند. اجرای کامل Compose پس از این اصلاح نیز Protocol **۱۷۲/۱۷۲**، Infrastructure/PostgreSQL **۲۳/۲۳** و E2E **۶ موفق، ۱ آزمون بار اختیاری skip** داشت.
- handshake تکراری روی همان اتصال اکنون SID معتبر همان connection را دوباره پاسخ می‌دهد و نشست/سوکت خودش را جایگزین نمی‌کند. تست مستقلی برای این رفتار افزوده شد.
- آزمون مستقیم dispatcher نشان می‌دهد فریم transport با SID نشست جایگزین‌شده پاسخ پایان با termination=`01` می‌گیرد؛ آزمون socket قطع TCP وسط فریم نیز graceful shutdown را تأیید می‌کند.
- ارجاع تکراری `Microsoft.Extensions.Hosting` از `WorkerService.csproj` حذف شد؛ پس از restore تازه، build بدون هشدار موفق شد.
- پس از تغییر retry و concurrency، **۸۸/۸۸ تست پروتکل و ۳/۳ integration سبز**؛ build WorkerService موفق و بدون هشدار.
- آزمون socket برای رد پیکربندی بافری که حتی یک فریم حداکثری را جا نمی‌دهد اضافه شد. آزمون `TcpServer_ResumesAllPipesAfterSlowOutboundConsumerUnderConcurrentInput` چهار اتصال واقعی loopback را هم‌زمان می‌بندد روی پاسخ اول؛ هرکدام ۱۶ MiB ورودی می‌فرستند و Pipe سقف ۵۱۲ بایتی دارد. ارسال socketها پیش از آزادسازی مصرف‌کننده متوقف و پس از آن کامل می‌شود؛ هر چهار handshake پاسخ معتبر می‌گیرند. این سناریوی قطعی pause/resume است، نه آزمون ظرفیت پایدار در هزار اتصال. سقف اتصال، idle timeout، shutdown، handshake معتبر/ردشده، جایگزینی، هم‌زمانی/تکرار و قطع وسط فریم نیز تست دارند؛ entryهای قفل keyed پس از خروج آخرین holder/waiter حذف می‌شوند.

## یافته‌های بررسی اولیه

## یافته‌های بررسی پایه (تاریخی)

موارد زیر snapshot آغاز کارند؛ نتیجهٔ جاری را از بخش‌های مرحله‌ای و جمع‌بندی بالاتر بخوانید.

- گزارش پایهٔ مرحلهٔ صفر و گزارش مرحلهٔ یک موجودند؛ گزارش وضعیت سراسری پیش از این بررسی وجود نداشت.
- Compose تست جداگانه و migrationهای EF در بررسی اولیه پیدا نشدند؛ Compose تست اکنون اضافه و در مرحلهٔ چهار توضیح داده شده است.
- `Program.cs` در نسخهٔ اولیهٔ این بررسی `EnsureCreatedAsync()` را فراخوانی می‌کرد؛ اکنون آن فراخوانی حذف و migration در startup پشت گزینهٔ صریحی قرار گرفته است.
- در بررسی پایه، فرمان‌ها با `Pending` پذیرفته می‌شدند و retry نقشه‌راه وجود نداشت؛ بخش مرحلهٔ شش، پیاده‌سازی و محدودیت retry فعلی را مستند می‌کند.
- در بررسی پایه، آزمون اجرایی، simulator عمومی، تست API/tenant و load test اجرا نشده بودند؛ نتایج بعدی در بخش‌های مرحلهٔ شش، هشت و نه ثبت شده‌اند.

## جمع‌بندی وضعیت و کارهای باقی‌مانده

نقشه‌راه هنوز کامل نیست. داده‌های synthetic در Compose ایزوله‌اند و هیچ کار production انجام نشده است. موارد تکمیل‌شده، جزئیات و شواهد تست را در بخش‌های مرحله‌ای همین سند ببینید. مهم‌ترین موارد باقیمانده:

- migration اولیه روی DB خالی آزموده شده؛ baseline و upgrade امن از schema قدیمی هنوز با snapshot قابل‌اعتماد ثابت نشده است.
- retry فرمان read مستقل از فریم ورودی، روی همان اتصال TCP زنده و هر ۳۰ ثانیه انجام می‌شود؛ سقف چهار ارسال کل است. محتوای فرمان و REQID ثابت می‌ماند و شمارهٔ فریم سرور برای هر ارسال جلو می‌رود؛ E2E واقعی TCP/شبیه‌ساز ارسال دوم و پاسخ موفق را روی همان session سنجید. پس از چهار تلاش، فرمان Timeout می‌شود و اتصال باز می‌ماند تا idle timeout عادی؛ write خودکار تکرار نمی‌شود.
- ممیزی عملیات حساس، tenant boundary و محدودیت خواندن رخدادهای audit به SystemAdministrator پیاده‌سازی و آزموده شده‌اند؛ پوشش تغییرات مدیریتی هنوز باز است. دوره‌های retention به‌ترتیب system event، communication، telemetry خام، raw record، frozen و alarm/event برابر ۹۰/۳۰/۳۶۵/۳۶۵/۳۶۵/۳۶۵ روز تعیین و در appsettings پایه فعال شده‌اند؛ حذف دسته‌ای روی دادهٔ synthetic آزموده شده است.
- شبیه‌ساز و E2Eهای مسیرهای اصلی وجود دارند؛ fixtureهای مستقل برگرفته از بردار رسمی، طیف خطاهای عمومی شبکه/پروتکل و سناریوهای گستردهٔ read/write/record هنوز ناقص‌اند.
- آزمون بار ۵۰۰۰ اتصال موفق شد، اما cadence هدف ۲۰ ثانیه رعایت نشد. اجرای طولانی و fault زیر بار، peak منابع/connection pool به‌صورت زمان‌مند، metrics exporter/alerts و ظرفیت توافق‌شده هنوز اثبات نشده‌اند.
- backup/restore پایگاه محلی به‌شکل آزمایشی round-trip شده؛ backup هماهنگ firmware/spool و runbook rollback نسخه برای تحویل عملیاتی هنوز آماده نیستند. retention با دوره‌های مصوب در تنظیمات منبع فعال است؛ روی VPS یا دادهٔ عملیاتی اعمال نشده است. health/readiness واقعی با DB تست بررسی شده است.
- build کامل solution روی Linux با `EnableWindowsTargeting` تأیید شده است؛ اجرای Windows Forms روی Linux جزو این تأیید نیست.

هیچ‌یک از نتایج محلی مجوز انتشار روی VPS یا تغییر دیتابیس عملیاتی نیست.

## مرحلهٔ چهار — schema، migration و مدل داده (پیشرفت جزئی؛ ارتقای schema قبلی باز)

- migration اولیهٔ EF با نام `20261013171107_InitialSchema` و `WaterMeterDbContextModelSnapshot` تولید شد. مدل snapshot با `migrations has-pending-model-changes` بررسی شد و تغییر مدلِ ثبت‌نشده ندارد.
- migration افزایشی `20261013182628_AddCommandAttemptAndRevision` ستون‌های `AttemptCount` و `Revision` را با default صفر و index جست‌وجوی فرمان‌های منتظر افزود.
- پس از مشاهدهٔ drift در volume محلی تست، migration افزایشی و شرطی `20261014170000_RepairDeviceCommandAttemptSessionId` اضافه شد: اگر migration قبلی در یک اجرای قدیمی بدون ستون `SessionId` ثبت شده باشد، ستون را با مقدار اولیهٔ صفر اضافه می‌کند؛ روی schema تازه no-op است و Down دادهٔ نشست را حذف نمی‌کند. مسیر ترمیم روی volume تست و مسیر no-op روی PostgreSQL موقت خالی آزموده شد؛ هیچ دیتابیس عملیاتی بررسی یا تغییر داده نشد.
- Compose تست مستقل `docker-compose.test.yml` شامل PostgreSQL 17، WorkerService و runner آزمون‌های Protocol، Infrastructure و API-to-TCP E2E است؛ profile اختیاری `simulator` هم terminal simulator را اجرا می‌کند. پورت‌های loopback میزبان 55432 (PostgreSQL)، 25080 (HTTP) و 25502 (TCP) هستند؛ پروژه/volumeها و credentialها مختص تست‌اند. اجرای کامل در ۱۵ اکتبر ۲۰۲۶ پس از آزمون retention: Protocol **۱۵۸/۱۵۸**، Infrastructure/PostgreSQL **۱۸/۱۸**، E2E **۵/۵** و آزمون بار اختیاری **۱ skip**. health check موفق شد؛ worker retention به‌علت تنظیم پیش‌فرض غیرفعال ماند؛ سرویس‌های تست در پایان متوقف شدند و volumeها حفظ شدند. راهنمای اجرا در `docs/local-docker-test-fa.md` است.
- پروژهٔ `WaterMeterServer.Infrastructure.Tests` به solution اضافه شد و دو آزمون PostgreSQL دارد: migration/schema (۱۸ جدول برنامه، ۱۵ FK و انواع ستون کلیدی) و round-trip مقدار دقیق در transaction rollback‌شونده. با اجرای PostgreSQL 17 محلی، نتیجه **۲/۲ موفق** بود.
- دستورات بازتولید آزمون integration:
  ```sh
  docker compose -p aria-sanjesh-mdm-test -f docker-compose.test.yml up -d --wait
  dotnet test WaterMeterServer.Infrastructure.Tests/WaterMeterServer.Infrastructure.Tests.csproj --no-restore -m:1 -nodeReuse:false
  docker compose -p aria-sanjesh-mdm-test -f docker-compose.test.yml down
  ```
- EF Design `10.0.10` به‌عنوان وابستگی خصوصی ابزار توسعه اضافه و restore شد؛ factory زمان طراحی فقط از credential ثابت و مخصوص DB تست localhost استفاده می‌کند.
- migrationها از DB خالی `mdm_test` در PostgreSQL 17 کانتینر تست اعمال شدند. بررسی read-only، ۱۸ جدول برنامه، ۱۵ foreign key و انواع ستون کلیدی را تأیید کرد؛ سه integration test برای schema، دقت ذخیره‌سازی و race همگی سبزند.
- `EnsureCreatedAsync()` از startup حذف شد. اجرای migration در startup فقط با `Database:ApplyMigrationsOnStartup=true` فعال می‌شود و در appsettings/Compose به‌طور پیش‌فرض خاموش است؛ فعال‌سازی برای DB قدیمی تا زمان ساخت baseline و تطبیق drift مجاز نیست.
- `DataRetentionWorker` برای system event، communication log، telemetry خام، raw record، daily frozen و alarm/event نگهداری قابل‌تنظیم و حذف دسته‌ای دارد. مالک داده دوره‌ها را به همین ترتیب ۹۰/۳۰/۳۶۵/۳۶۵/۳۶۵/۳۶۵ روز تعیین کرد؛ مقادیر در `appsettings.json` فعال‌اند، با اجرای روزانه و batch=1000. صفر یک گروه را غیرفعال می‌کند و `Retention:Enabled=false` کل worker را خاموش می‌کند. آزمون PostgreSQL با batch=1 حذف فقط ردیف منقضی و حفظ دادهٔ تازه را سنجید؛ Compose کامل پس از این تغییر سبز شد. این تنظیمات روی VPS یا دادهٔ عملیاتی اعمال نشده‌اند.
- migration `20261015090000_AddRetentionIndexes` برای اجرای پاکسازی روی زمان دریافت `water_usage_records` و `daily_frozen_logs` index اضافه کرد؛ مدل EF و snapshot هم به‌روز شدند.
- پیش از فعال‌سازی migration در startup، `DatabaseMigrationSafety` وجود جدول‌های برنامه بدون marker migration اولیهٔ فعلی را تشخیص می‌دهد و fail-fast می‌کند. آزمون روی schema خالی اجازهٔ ادامه و روی schema legacy بدون marker رد صریح را تأیید می‌کند؛ این guard مسیر ارتقای schema legacy نیست.
- تست `Migration_upgrades_initial_schema_and_preserves_legacy_telemetry` یک schema موقت PostgreSQL را تا `20261013171107_InitialSchema` می‌سازد، دستگاه و telemetry قدیمی درج می‌کند، سپس باقی migrationها را اعمال می‌کند؛ داده حفظ و ستون nullable `ReportId` و index یکتای آن ایجادشده تأیید می‌شوند. تست schema خالی، این ارتقای synthetic و schema legacy بدون marker را جداگانه می‌سنجد؛ schemaهای موقت پس از تست حذف می‌شوند و volume عمومی تست تغییر نمی‌کند. اجرای کامل Compose در ۱۵ اکتبر ۲۰۲۶: protocol **۱۶۰/۱۶۰**، infrastructure **۲۲/۲۲**، E2E **۶ موفق، ۱ اختیاری skip**.
- معیار ارتقای schema موجود هنوز کامل نیست: ساختار live قبلی به‌صورت محلی/آفلاین قابل تأیید کامل نبود و migration initial را نباید کورکورانه روی DB دارای جدول اجرا کرد. آزمون محلی Docker اکنون runner دارد؛ تطبیق schema عملیاتی همچنان نیازمند snapshot/بازبینی مستقل و خارج از این اجرای محلی است.

## بازبینی انتقال وضعیت پاسخ فرمان

- `ProcessCommandResponseObject` موفقیت ذخیره را به state machine برمی‌گرداند. پاسخ ناقص، نامرتبط یا خطای ذخیره باعث خروج از `SendingCommand` نمی‌شود؛ افزایش SequenceNumber پس از موفقیت SaveChanges انجام می‌شود.
- آزمون رگرسیون `FrameDispatcher_TruncatedCommandResponseKeepsWaitingForResponse` از مسیر عمومی DispatchAsync تأیید می‌کند پاسخ کوتاه حالت انتظار، sequence و شمارهٔ فریم سرور را تغییر نمی‌دهد. اجرای تازهٔ مجموعهٔ پروتکل: ۸۹/۸۹ موفق؛ diff check موفق.
- این یادداشت تاریخی پیش از پیاده‌سازی timer سرور است. اکنون readهای 04/07/08 روی همان TCP باز هر ۳۰ ثانیه تا چهار ارسال کل retry می‌شوند؛ E2E هم پاسخ موفق در retry و هم exhaustion چهار ارسال و نادیده‌گرفتن پاسخ دیررس پس از Timeout را بررسی می‌کند (اجرای کامل ۱۸ اکتبر ۲۰۲۶).

## پیشرفت ذخیرهٔ تله‌متری

- `TelemetryBatchProcessor` دیگر batch را پس از سه خطای DB کنار نمی‌گذارد؛ همان batch تا موفقیت نگه داشته و با backoff حداکثر ۳۰ ثانیه retry می‌شود. مکث پنج‌ثانیه‌ای پس از batch موفق حذف شد.
- درج خام و تجمیع داخل تراکنش صریح انجام می‌شوند. اولویت تشخیص تکرار شناسهٔ پایدار `ReportId` است؛ `(DeviceId, RecordedAt)` فقط برای رکوردهای قدیمی فاقد شناسه، fallback است. رکورد جدید فقط یک‌بار به aggregation می‌رسد.

- `ReplayingCommittedTelemetryBatchDoesNotIncreaseAggregates` روی PostgreSQL با همان ReportId ولی RecordedAt متفاوت در replay اجرا می‌شود و تعداد خام و SampleCount هر سه تجمیع را بررسی می‌کند. اجرای آخر این نوبت: integration ۵/۵ موفق؛ build WorkerService بدون هشدار و خطا؛ diff check موفق.
## صف بادوام تله‌متری و گزارش‌ها — در حال تکمیل

- `DurableTelemetryBuffer` به DI سرویس متصل شد. هر رکورد ابتدا در فایل موقت نوشته و Flush(true) می‌شود، سپس با rename به فایل JSON آماده منتقل می‌شود؛ در Linux پوشهٔ spool نیز پس از rename و acknowledgement با `fsync` همگام می‌شود تا تغییرات نام فایل ثبت شوند. Pop فقط خواندن است و حذف با Acknowledge پس از commit انجام می‌شود. مسیر با `Telemetry:SpoolPath` و سقف با `Telemetry:MaxSpoolBytes` تنظیم می‌شود (پیش‌فرض ۲۵۶ MiB). همگام‌سازی پوشه در پیاده‌سازی فعلی برای سیستم‌عامل‌های غیر Linux انجام نمی‌شود.
- index مشترک spool در startup از فایل‌های موجود بازسازی می‌شود؛ ظرفیت/bytes و gaugeهای count/bytes/oldest از همان نمای حافظه‌ای می‌آیند و انتخاب batch قدیمی‌تر از ساختار مرتب استفاده می‌کند، نه پیمایش و sort کل پوشه در هر بار Pop. آزمون restart، ترتیب oldest-first و آزادشدن ظرفیت پس از acknowledgement را می‌پوشاند. هزینه و throughput واقعی این مسیر هنوز load-test نشده‌اند.
- دو Compose استقرار volume اختصاصی telemetry-spool دارند. هیچ Compose استقراری اجرا نشد. صف یک مصرف‌کننده و یک مالک برای هر مسیر دارد؛ فایل قفل از مالک هم‌زمان دوم جلوگیری می‌کند.
- ظرفیت پر، خطای دیسک یا payload غیرقابل‌سریال‌سازی باعث رد پذیرش می‌شود. خطاهای ProcessTelemetryObject دیگر بلعیده نمی‌شوند. فایل JSON خراب/ناسازگار هنگام خواندن به `quarantine/*.json` منتقل می‌شود؛ بایت اصلی حفظ می‌شود، ظرفیت آن همچنان مصرف‌شده حساب می‌شود و gaugeهای `*.spool.quarantined.records/bytes` وضعیت را نشان می‌دهند. صف فایل خراب را حذف یا ACK نمی‌کند و پردازش فایل‌های سالم بعدی را ادامه می‌دهد. بازیابی/بازپردازش محتوا از quarantine هنوز دستی است.
- تست‌های `TelemetrySpoolQuarantinesMalformedRecordAndContinuesWithoutLosingBytes` و `DurableReportSpoolQuarantinesMalformedReportAndContinuesWithoutLosingBytes` فایل JSON خراب را در هر دو spool به‌صورت دقیق حفظ می‌کنند، پردازش report بعدی را assert می‌کنند و باقی‌ماندن quarantine پس از restart را می‌سنجند؛ اجرای هدفمند Protocol در ۱۵ اکتبر ۲۰۲۶ **۲/۲** موفق شد.
- آزمون `DispatcherDoesNotAcknowledgeFrozenReportWhenDurableSpoolIsFull` رفتار Dispatcher در ظرفیت پُر را می‌سنجد: `IOException` بالا می‌آید، پاسخ ACK cache نمی‌شود و فایل گزارش پذیرفته‌شده ساخته نمی‌شود. این آزمون مسیر TCP/کنتور را پوشش نمی‌دهد.
- طبق تصمیم کاربر، شناسهٔ SHA-256 هر گزارش شامل meter، SID نشست، MID فریم، Object ID، داده و در صورت وجود زمان گزارش است. دو MID جدا حتی با payload یکسان دو گزارش می‌سازند؛ duplicate همان فریم در همان نشست پیش از parse در dispatcher حذف می‌شود. reconnect SID تازه دارد، پس بازفرستی که پس از reconnect برسد دوباره ثبت می‌شود؛ این پیامد انتخاب «هر MID جدا» است. ستون‌های nullable و unique-filtered index برای داده‌های قدیمی بدون شناسه حفظ شده‌اند.
- آزمون PostgreSQL `Durable_alarm_and_frozen_reports_replay_idempotently_after_database_commit` برای `B064`, `B05C`, `B070` و `70EE` محتوای یکسان با MIDهای متفاوت می‌فرستد: هر MID یک ReportId و log مستقل دارد؛ اجرای دوبارهٔ همان batch هیچ log دیگری اضافه نمی‌کند. snapshotهای جاری همچنان یک ردیف به‌ازای دستگاه می‌مانند.
- آزمون PostgreSQL `Durable_report_spool_recovers_backlog_after_database_outage_and_restart` خرابی DB و restart worker گزارش را با ۱۵۰ گزارش B064 بررسی می‌کند: هنگام outage هر ۱۵۰ فایل در spool باقی ماندند و هیچ log ثبت نشد؛ worker جایگزین پس از بازگشت DB همه را بدون خطا persist و spool را تخلیه کرد. اجرای هدفمند Infrastructure **۱/۱** و مجموعهٔ کامل Infrastructure/PostgreSQL در ۱۵ اکتبر ۲۰۲۶ **۲۳/۲۳** موفق شد.
- اعتبارسنجی مشخص این قاعده در ۱۵ اکتبر ۲۰۲۶ روی PostgreSQL تازهٔ Compose load موفق شد: تست `Durable_alarm_and_frozen_reports_replay_idempotently_after_database_commit` برابر **۱/۱** سبز؛ MIDهای متفاوت جدا ماندند و replay شناسهٔ قبلی ردیف جدید نساخت.
- گزارش‌های `B064H`, `B05CH`, `B070H` و `70EEH` اکنون در `DurableTelemetryReportBuffer` زیر مسیر `Telemetry:SpoolPath/reports` صف می‌شوند. payload و شناسهٔ پایدار پیش از پاسخ فریم روی دیسک ثبت و flush می‌شوند؛ worker تراکنشی پس از commit فایل را acknowledge می‌کند. `B064H` با نوع `IdentificationReport` و شناسهٔ ۱۲رقمی BCD ذخیره می‌شود؛ `B070H` برای هر MID به‌عنوان `StatusReport` با payload خام hex ذخیره می‌شود؛ logهای تغییر وضعیت و رخداد از ReportId والد مشتق می‌شوند تا replay همان فریم idempotent بماند و MID جدا حذف نشود. سقف جداگانهٔ spool گزارش‌ها پیش‌فرض ۶۴ MiB است؛ مجموع سقف‌های دو صف فعلاً ۳۲۰ MiB است.
- سناریوی integration `Durable_spool_replay_after_commit_before_ack_survives_restart_without_double_aggregation` ابتدا اتصال ناموفق به localhost:55439 را پس از lease شبیه‌سازی می‌کند، فایل صف را حفظ می‌کند، سپس پس از بازگشت PostgreSQL commit می‌کند و restart میان commit و acknowledgement را با replay ایمن می‌سنجد. `Durable_alarm_and_frozen_reports_replay_idempotently_after_database_commit` برای `B064H`, `B05CH`, `B070H`, `70EEH` payload یکسان را با MIDهای جدا ثبت می‌کند و replay همان batch را تکرار می‌کند؛ MIDهای جدا logهای مستقل می‌سازند و replay رکورد اضافه نمی‌سازد. آزمون‌های صف گزارش بازیابی پس از reopen، حذف پس از acknowledgement و برخورد شناسه با payload متفاوت را می‌پوشانند.
- هر دو durable worker از `DatabaseRetrySchedule` مشترک استفاده می‌کنند: فاصله از ۲ ثانیه برای اولین failure به‌صورت خطی زیاد و در ۳۰ ثانیه سقف می‌شود؛ `IDatabaseRetryDelay` زمان انتظار را injectable می‌کند و production به `Task.Delay` لغوپذیر متصل است. آزمون‌های `Durable_spool_recovers_large_backlog_after_database_outage_and_restart` و `Durable_report_spool_recovers_backlog_after_database_outage_and_restart` با ۱۵۰ ورودی و DB ناموجود، ۱۱ retry واقعیِ اتصال را انجام می‌دهند و delayهای مجازی ۲ تا ۲۲ ثانیه با مجموع ۱۳۲ ثانیه را assert می‌کنند؛ بنابراین outage زمان‌بندی‌شدهٔ چنددقیقه‌ای بدون sleep دیواری شبیه‌سازی می‌شود. پس از توقف worker، ماندن صف و خالی‌بودن DB تأیید می‌شود؛ worker جایگزین backlog را drain می‌کند و رکوردها، aggregation/شناسه‌ها و حذف فایل پس از acknowledgement سنجیده می‌شوند.
- آزمون `Slow_database_timeout_keeps_spooled_record_until_retry_succeeds` با trigger آزمایشی `pg_sleep(2)` و timeout یک‌ثانیه‌ای، timeout و retry worker را مشاهده می‌کند؛ spool تا رفع کندی باقی می‌ماند و سپس همان report ذخیره و acknowledge می‌شود.
- fault-under-load در Compose load هم بررسی شد: PostgreSQL پس از ثبت ۱۴۱۰۰ از ۱۴۵۰۰ report برای ۱۰ ثانیه pause شد، سپس unpause شد. load runner همهٔ ۱۴۵۰۰ رکورد را بدون خطای پروتکل تأیید کرد؛ drain در این fault-run **۱۷٫۶۹s**، peak spool **۵۲۰۰**، peak اتصال DB **۱۰۳/۳۰۰** و pool Worker **۱۰۰/۱۰۰** بود. sampler پس از خطای transient DB reconnect می‌کند و حلقهٔ drain نیز تا timeout برای برگشت DB تلاش می‌کند. این آزمون قطعی ۱۰ثانیه‌ای را پوشش می‌دهد، نه outage چنددقیقه‌ای یا اختلال TCP.
- آزمون `ConcurrentMetersKeepAcceptedRecordsWhenSharedSpoolCapacityIsReached` دو producer کنتور را هم‌زمان زیر سقف ظرفیت spool اجرا می‌کند؛ ورودی‌های اضافه با خطای ظرفیت رد می‌شوند و فایل‌های پذیرفته‌شده بدون تکرار باقی می‌مانند. این آزمون مسیر TCP/dispatcher زیر backpressure را پوشش نمی‌دهد.
- migration اصلاحی روی volume تست نگه‌داری‌شده اعمال شد و suite روی آن **۱۳/۱۳ integration test** سبز شد؛ آزمون واقعی `FrameDispatcher` تأیید می‌کند پاسخ با Function Code نامرتبط یا دیررس، فرمان را تغییر نمی‌دهد. آزمون‌های protocol ثبت B05C پیش از پاسخ ادامه و جدایی MIDهای هم‌محتوا را می‌سنجند. آخرین نتیجهٔ protocol **۱۳۲/۱۳۲** و build WorkerService بدون warning/error است.
- **مرحلهٔ ۵ هنوز کامل نیست.** برای هر دو spool، DB ناموجود طی ۱۱ تلاش با schedule مجازی ۱۳۲ثانیه‌ای، باقی‌ماندن backlog و recovery پس از restart آزموده می‌شود؛ زمان چنددقیقه‌ای در این تست شبیه‌سازی شده و outage چنددقیقه‌ای با ساعت واقعی هنوز اجرا نشده است. timeout/بازیابی DB کند، pause ده‌ثانیه‌ای PostgreSQL زیر بار و کمبود واقعی فضای فایل‌سیستم نیز پوشش دارند. آزمون ENOSPC روی tmpfs محدود ۱۶ MiB انجام شد؛ هر دو spool ورودی را با خطای I/O رد کردند و فایل پذیرفته‌شده/موقت باقی نگذاشتند. آزمون E2E `DisconnectMidTelemetryFrameDoesNotSpoolOrAcknowledgeReport` قاب معتبر 70F2 را در میانهٔ TCP قطع می‌کند و نبود ACK، ردیف DB و فایل spool را تأیید می‌کند. JSON خراب به‌طور پایدار quarantine می‌شود تا reportهای سالم بعدی پیش بروند؛ recovery آن هنوز دستی است. اجرای واقعی outage چنددقیقه‌ای و تنظیم batch/concurrency بر پایهٔ بار باقی است. file index در startup از filesystem ساخته می‌شود؛ تغییر بیرونی فایل‌ها هنگام اجرای process پشتیبانی نمی‌شود.
- دستورالعمل تشخیصی غیرمخرب برای نگهداری نسخهٔ اصلی spool، بررسی روی کپی، بازیابی ورودی‌های سالم و پرهیز از حذف فایل خراب در `docs/telemetry-spool-operations-fa.md` ثبت شد. این راهنما ابزار quarantine/repair نیست و آزمون‌های بار و fault-injection مرحلهٔ ۵ را جایگزین نمی‌کند.
- آزمون PostgreSQL `Out_of_order_reports_and_skewed_terminal_clock_aggregate_by_server_receive_time` جدیدترین گزارش را در batch اول و گزارش‌های قدیمی‌تر را در batch بعدی، همراه ساعت‌های ترمینال پرت، ذخیره می‌کند؛ تجمیع ساعتی/روزانه/ماهانه را بر اساس `RecordedAt` سرور و مقادیر تجمعی مرتب‌شده می‌سنجد. اجرای هدفمند پس از تقویت سناریو، روی volume مجزای Compose test در ۱۵ اکتبر ۲۰۲۶: **۱/۱ موفق**. رفتار افزایش/ریست واقعی شمارندهٔ کنتور به قاعدهٔ دامنه‌ای نیاز دارد.
- اجرای کامل `WaterMeterServer.Infrastructure.Tests` پس از افزودن این سناریو، در test-runner کانتینری با PostgreSQL و tmpfs محدود: **۲۴/۲۴ موفق** در ۱۵ اکتبر ۲۰۲۶. اجرای میزبان‌محور همان suite به‌علت نبودن tmpfs اختصاصی آزمون ENOSPC یک مورد را fail کرد؛ اجرای کانتینری نتیجهٔ معتبر این مجموعه است.
- پس از گسترش outage testها به ۸ retry، اجرای هدفمند `Durable_spool_recovers_large_backlog_after_database_outage_and_restart` و `Durable_report_spool_recovers_backlog_after_database_outage_and_restart` در test-runner کانتینری هرکدام **۱/۱ موفق** شد؛ پس از outage نزدیک یک‌دقیقه‌ای، ۱۵۰ گزارش یا record حفظ و سپس بدون تکرار aggregate/log تخلیه شدند.
- هر دو worker دوام‌دار gaugeهای `telemetry.pipeline.degraded` و `telemetry.reports.pipeline.degraded` را عرضه می‌کنند: هنگام خطای پردازش batch برابر ۱ می‌شوند و پس از پردازش و acknowledgement موفق به صفر برمی‌گردند. این gauge مکمل counter retry است و به‌تنهایی سلامت کل API/TCP را نمی‌سنجد.
- اجرای کامل Compose تست در ۱۵ اکتبر ۲۰۲۶ پس از اضافه‌شدن مسیر durable B064: Protocol **۱۷۱/۱۷۱**، Infrastructure/PostgreSQL **۲۲/۲۲** و E2E **۶ موفق، ۱ تست بار اختیاری skip**؛ سرویس‌های Worker/PostgreSQL پس از پایان آزمون متوقف شدند و volume تست حفظ شد.

## مرحلهٔ شش — مسیر فرمان API تا پاسخ کنتور (پیاده‌سازی و آزمون‌های محلی تکمیل؛ معیارهای عملیاتی باز)

- هر دو endpoint ساخت فرمان (`/requests` و `/commands`) اکنون به `CommandSubmissionService` مشترک متصل‌اند؛ تبدیل‌های مختص UI/API در endpoint می‌مانند، اما ایجاد ردیف‌های Pending و flag کنتور در یک مسیر و تراکنش انجام می‌شود.
- سرویس مشترک تعداد فرمان‌ها، شناسهٔ ۱۶بیتی، Function Code پشتیبانی‌شده، تک‌فرمانی بودن 07H/08H و طول payloadهای آن‌ها را کنترل می‌کند.
- هر دو API ساخت فرمان اکنون `Idempotency-Key` می‌خواهند. مقدار ورودی به‌صورت hash برای هر فرمان/جایگاه ذخیره می‌شود؛ درخواست هم‌کلید و هم‌محتوا همان tracking ID را برمی‌گرداند، استفادهٔ مجدد با محتوای متفاوت 409 است و unique index رقابت دو درخواست هم‌زمان را حل می‌کند.
- هر دو endpoint خام و هوشمند از `CommandObjectCatalog` مشترک استفاده می‌کنند؛ کنتور/شناسهٔ ناشناخته، mode/FunctionCode ناسازگار، طول اشتباه و قواعد `B055`, `70DA`, `200E` رد می‌شوند. لایهٔ scope برای نقش‌های `TenantReader`, `TenantOperator`, `SystemAdministrator` اضافه شده است: کد tenant باید دقیقاً به یک tenant فعال برسد؛ فهرست کنتورها، جزئیات/فهرست فرمان‌ها، ثبت فرمان و endpointهای firmware در scope محدود می‌شوند و Reader فقط GET/HEAD دارد. E2E با API key از نوع Reader، GET=200 و ثبت فرمان/آپلود firmware=403 را تأیید کرد؛ همچنین جداسازی tenant را بین tenant خودی و tenant دیگر بررسی کرد. upload فریمور سقف ۱۰۰ MiB، نسخهٔ محدود به حروف/ارقام/`-_`، نام فایل مستقل از ورودی کاربر، مسیر مبتنی بر شناسهٔ DB و cleanup فایل پس از شکست ذخیره دارد. E2E نام فایل و version دارای `../` را می‌فرستد و مسیر ذخیره‌سازی امن و cleanup را بررسی می‌کند. نوشتن `70F4H`/`70F5H` عمداً تا حل تعارض Word/Excel غیرفعال است.
- انقضای فرمان ارسال‌نشده اکنون وضعیت مستقل `QueueExpired` دارد؛ پس از timeout یا queue expiry، پرچم `HasPendingCommands` از وجود فرمان‌های Pending واقعی دوباره محاسبه می‌شود.
- آزمون PostgreSQL `Concurrent_command_submissions_with_same_idempotency_key_return_one_request` دو submit هم‌زمان، replay و استفادهٔ متعارض از همان کلید را بررسی می‌کند. آخرین integration suite **۱۳/۱۳** و protocol suite **۱۳۲/۱۳۲** سبز است؛ WorkerService build بدون warning/error دارد.
- اگر response به attempt فرمان نهایی‌شده برسد، dispatcher با Device, SID, sequence, function و status نهایی warning ساخت‌یافته می‌نویسد و response را نادیده می‌گیرد؛ نه وضعیت فرمان را باز می‌کند و نه payload را به فرمان دیگری نسبت می‌دهد. `Late_response_does_not_reopen_or_complete_finalized_command` این رفتار را روی PostgreSQL بررسی می‌کند.
- آزمون E2E `Authenticated_api_read_command_retries_on_same_silent_tcp_connection_and_completes` با WorkerService و PostgreSQL تست اجرا می‌شود: درخواست‌های بدون توکن 401 می‌گیرند؛ قرارداد idempotency، login نسخه‌دار، جداسازی tenant، read روی TCP باز و ساکت، retry پس از ۳۰ ثانیه روی همان اتصال، ثابت‌ماندن session/REQID و tracking نهایی `Succeeded` را بررسی می‌کند. سناریوی قطع وسط write و چهار حالت malformed frame نیز آزموده می‌شوند. در ادامهٔ همین تست، چهار ارسال کل، timeout، بازماندن اتصال و پاسخ دیررس بررسی می‌شود؛ API پس از آن Timeout باقی می‌ماند. آخرین Compose در ۱۸ اکتبر ۲۰۲۶: Protocol ۱۷۳/۱۷۳، Infrastructure ۳۴/۳۴، E2E ۶ موفق و ۱ load اختیاری skip.
- پیکربندی Compose عادی و سرور برای API key و login، role و tenant code می‌پذیرد؛ roleهای tenant-scoped باید به کد یک tenant فعال موجود اشاره کنند. نقش `SystemAdministrator` می‌تواند بدون tenant تنظیم شود. نمونهٔ متغیرها در `.env.example` است. هر دو Compose با مقادیر آزمایشی از نظر ساختاری معتبرند.
- قرارداد OpenAPI نسخهٔ `1.0.0` اکنون روی مسیرهای `/api/v1` هم ارائه می‌شود؛ مسیرهای `/api` به‌عنوان alias سازگاری حفظ شده‌اند. E2E، login نسخه‌دار، GET نسخه‌دار و 401 پیش از احراز هویت را بررسی می‌کند.
- پیاده‌سازی و معیارهای محلی مرحلهٔ ۶ تکمیل‌اند: API-to-TCP، tracking، tenant boundary، قطع کامل/جزئی، پاسخ نامرتبط/مثبت/منفی، چهار ارسال read با فاصلهٔ ۳۰ثانیه‌ای روی همان TCP، session/sequence ثابت و پاسخ دیررس پس از Timeout آزموده شده‌اند. پاسخ دیررس فرمان نهایی را باز نمی‌کند؛ اتصال تا idle timeout عادی باز می‌ماند و write خودکار تکرار نمی‌شود چون نتیجهٔ قطع ارتباط مبهم است. آزمون کنتور واقعی و تطبیق مستقل با سخت‌افزار، معیار عملیاتی جداگانه‌اند.
- در ادامه، GET جزئیات فرمان `NextActionAt` را هم برمی‌گرداند: برای فرمان ارسال‌نشده مهلت queue و برای فرمان ارسال‌شده زمان اقدام بعدی. پاسخ‌های read/write اکنون باید دقیقاً همان Object IDهای batch را یک‌بار و با طول کامل داشته باشند؛ پاسخ record/negative باید با Object ID فرمان یکی باشد. lookup پاسخ فقط فرمان Pendingای را می‌بیند که واقعاً attempt ارسال داشته؛ این مانع complete شدن یک درخواست queue‌شده با sequence قدیمی/پیش‌فرض است.
- batch فرمان‌ها شناسهٔ تکراری یکسان را در یک frame دوبار نمی‌فرستد؛ درخواست‌های هم‌شناسه جداگانه نوبت می‌گیرند. Location پاسخ 202 برای یک فرمان به tracking URL همان فرمان اشاره می‌کند.

## شبیه‌ساز ترمینال/FOTA و آزمون سناریو

- سناریوی `duplicate-report` گزارش اولیه را دوباره با همان بایت‌ها، MID و frame number می‌فرستد و برابری کامل قاب پاسخ cached را assert می‌کند. برای جلوگیری از پایان نشست پس از گزارش اول، یک فرمان read در صف لازم است. peer loopback آزمون فریم فرمان را می‌سازد؛ آزمون مستقل `FrameDispatcher_ReplaysCachedResponseForDuplicateTransportFrame` رفتار cache سرور را پوشش می‌دهد. در ۱۵ اکتبر ۲۰۲۶، آزمون‌های simulator **۲۶/۲۶** و کل Protocol **۱۳۸/۱۳۸** سبز شدند؛ اجرای کامل Compose پیش از این سناریو **۱۳۶/۱۳۶ Protocol، ۱۳/۱۳ Infrastructure و ۵/۵ E2E** بود.
- سناریوی `invalid-object` یک قاب گزارش سالم با شیء 70F2 و طول ۴۹‌بایتی می‌فرستد و End Frame عادی را بررسی می‌کند؛ آزمون Dispatcher جداگانه طول‌های ۴۹ و ۵۱ را می‌سنجد و ثابت می‌کند هیچ telemetry در spool ثبت نمی‌شود. در ۱۵ اکتبر ۲۰۲۶ آزمون‌های simulator **۲۸/۲۸** و کل Protocol **۱۴۲/۱۴۲** سبز شدند.

- سناریوی `sequence-failure` به شبیه‌ساز افزوده شد: پس از handshake یک گزارش با توالی معتبر ارسال می‌شود، سپس یک خطای انتخابی `--sequence-fault mid|session|frame` ساخته و پاسخ رد آن بررسی می‌شود. آزمون loopback هر سه حالت پرش MID، SID نادرست و frame number عقب‌رفته را می‌سنجد. در ۱۵ اکتبر ۲۰۲۶، آزمون اختصاصی شبیه‌ساز **۲۴/۲۴** و کل مجموعهٔ Protocol **۱۳۶/۱۳۶** سبز شد.

- `FotaSimulatorTests.DownloadFailureScenarioReportsFailureAndValidatesEndFrame` یک peer آزمایشی TCP روی loopback اجرا می‌کند: handshake، درخواست 430CH، گزارش رد دانلود 4304H با علت، و پایان ارتباط را parse/اعتبارسنجی می‌کند. آزمون نشان می‌دهد شبیه‌ساز خروجی سناریوی failure را به‌عنوان اجرای موفق سناریو گزارش می‌کند.
- سناریوی `malformed-report` در شبیه‌ساز پس از handshake یک گزارش خراب می‌فرستد؛ faultهای CRC، طول، Tail و padding نامعتبر با peer آزمایشی loopback و `FrameParser` سمت سرور بررسی می‌شوند. E2E قطع وسط write، بعد از بررسی disconnect و `WriteFailedUnknown`، simulator را برای هر چهار fault به `TcpServer` واقعی با PostgreSQL تست دوباره وصل می‌کند؛ هیچ‌کدام پاسخ نمی‌گیرند و فرمان Pending و attempt count ثابت می‌مانند. سناریوی `handshake-failure` نیز پاسخ رد handshake را از peer loopback می‌پذیرد و parse تنظیمات CLI آن آزموده می‌شود. اجرای کامل Compose پس از این گسترش: Protocol **۱۳۲/۱۳۲**، Infrastructure **۱۳/۱۳** و E2E **۵/۵**؛ load اختیاری **۱ skip**.
- آزمون `TransferScenariosCompleteAndReportExpectedStatuses` transfer، status پذیرش 01/02، 4305، chunkهای 4306/4307، retry درخواست offset در `crc-retry`، reconnect و نتیجهٔ نصب 05/06 را با peer اسکریپت‌شده بررسی می‌کند. این آزمون‌ها FotaSimulator و FrameParser را از طریق TCP واقعی loopback اجرا می‌کنند، ولی WorkerService و DB را وارد مسیر نمی‌کنند.
- سناریوی `read-command` روی loopback و E2E اجرا می‌شود: handshake، گزارش آغازین خالی، دریافت یک فرمان read، پاسخ با REQID/object/payload و اعتبارسنجی End Frame. شناسهٔ شیء و payload پاسخ از CLI قابل تنظیم‌اند (پیش‌فرض `70DA` و `01`). سازنده و parser فریم در خود simulator مستقل از `ProtocolBuilder` و `FrameParser` هستند؛ peer آزمون loopback برای ارسال درخواست و بررسی خروجی از پیاده‌سازی مرجع server استفاده می‌کند.
- گزینهٔ `--read-response-rejected true` در سناریوی simulator read، پاسخ مستقل
- E2E با WorkerService/PostgreSQL واقعی قطع پس از ارسال کامل، tracking حالت Pending/Sent، reconnect simulator، پاسخ read مثبت و منفی و نتیجه‌های `Succeeded`/`Failed` را بررسی می‌کند؛ تست retry موفق دو attempt را می‌بیند و `read-command-retry-late-response` چهار ارسال کل، پاسخ دیررس و حفظ Timeout را می‌سنجد. سیزده سناریوی مستند (`success`, `crc-retry`, `resume`, `download-failure`, `install-failure`, `read-command`, `read-command-retry`, `read-command-retry-late-response`, `malformed-report`, `handshake-failure`, `sequence-failure`, `duplicate-report`, `invalid-object`) در `SimulatorOptions` آزموده می‌شوند. گزینه‌های `--socket-write-chunk-size` و `--socket-write-delay-ms` برای فرستادن فریم‌های simulator در قطعه‌های TCP اضافه شدند؛ آزمون `ReadCommandScenarioRespondsToServerRequestWithoutUsingServerPacketBuilder` قطعه‌های ۲‌بایتی با مکث ۱ms را در مسیر handshake/read/end می‌فرستد و آزمون Parse تنظیمات CLI را می‌سنجد. سرویس simulator در Compose تست با profile اختیاری `simulator` قابل اجراست؛ باید پیش از اجرا meter و فرمان read در DB تست آماده باشند. سناریوهای عمومی خرابی شبکه، چندکنتوری/بار، fixtureهای رسمی مستقل از server و پاسخ write/record مثبت/منفی گسترده هنوز باقی‌اند.
- آخرین نتیجهٔ مجموعهٔ پروتکل پس از افزودن سناریوی handshake failure: **۱۳۲/۱۳۲**؛ loopback فقط روی localhost اجرا شد.
- اجرای کامل Compose پس از اصلاح فریم‌های تست پاسخ فرمان و افزودن پوشش نتیجه‌های write در ۱۵ اکتبر ۲۰۲۶: Protocol **۱۷۳/۱۷۳**، Infrastructure/PostgreSQL **۲۷/۲۷** و E2E **۶ موفق، ۱ بار اختیاری skip**. سرویس‌های test پس از اجرا متوقف و volumeها حفظ شدند.
- جدول `device_command_attempts` و migration مستقل اضافه شد: هر تلاش با session، sequence و وضعیت `Prepared` قبل از write ثبت می‌شود؛ پس از `FlushAsync` به `Sent` و در خطای write به `WriteFailedUnknown` تبدیل می‌شود. آزمون E2E با stream واسط، پنج بایت از قاب خروجی را روی TCP واقعی می‌نویسد و سپس خطا می‌دهد؛ دیتابیس `WriteFailedUnknown` را ثبت می‌کند و فرمان همچنان `Pending` است. جزئیات attemptها از GET فرمان دیده می‌شود. پاسخ با همان session و sequence به attempt تاریخی وصل می‌شود؛ بنابراین پاسخ دیررس تلاش قبلی، اگر قبل از نهایی‌شدن فرمان برسد، به همان فرمان می‌رسد و با sequence درخواست دیگری اشتباه نمی‌شود.
- تلاش‌های فرمان و idempotency migration نسخه‌دار دارند؛ PostgreSQL integration suite روی volume محلی حفظ‌شده و DB تازه هر دو **۸/۸** سبز شد. کانتینر تست در پایان هر اجرا متوقف و volume پایدار حفظ می‌شود.
- **مرحلهٔ ۶ از نظر پیاده‌سازی و آزمون محلی کامل است؛ آماده‌سازی عملیاتی هنوز باز است:** E2E چهار ارسال کل، فاصلهٔ زمان‌بندی، اتصال باز پس از timeout، پاسخ دیررس و حفظ وضعیت نهایی را سنجیده است. retry write عمداً انجام نمی‌شود چون نتیجهٔ قطع ارتباط مبهم است. آزمون با کنتور/برد واقعی و تأیید قرارداد firmware/hardware جداگانه لازم است.

- نمونه‌بردار منابع به stream پیوستهٔ Docker stats تغییر کرد. اجرای ۱۵ اکتبر ۲۰۲۶ با ۵۰۰۰ کنتور و ۱۴۵۰۰ گزارش بدون خطا تمام شد؛ ۲۸۷ نمونه برای هر کانتینر ثبت شد. CPU/RAM peak runner **۹۹٫۵۱٪/۹۵٫۶ MiB**، Worker **۹۴٫۲۶٪/۹۳٫۷ MiB** و PostgreSQL **۹۹٫۱۷٪/۷۲٫۵ MiB** بود. سنجش peak یک profile اکنون موجود است؛ cadence هدف بیست‌ثانیه‌ای، اجرای طولانی/تکرارشونده و profileهای دیگر همچنان باز هستند.

## مرحلهٔ هفت — ممیزی عملیات حساس API (پیاده‌سازی پایه)

- endpointهای `/api/audit/events` و `/api/v1/audit/events` فقط برای `SystemAdministrator` رخدادهای `ApiAudit` را با `limit` حداکثر ۱۰۰ و cursor مبتنی بر شناسه ارائه می‌کنند؛ `ExceptionDetails` و دسته‌های دیگر لاگ برگردانده نمی‌شوند. درخواست نقش‌های دیگر 403 می‌گیرد و تلاش ردشده نیز audit می‌شود. API key مستقل اختیاری `API_ADMIN_KEY` با نقش ثابت SystemAdministrator اضافه شده؛ آزمون Compose از کلید test-only جدا استفاده می‌کند. آزمون کامل Compose در ۱۵ اکتبر ۲۰۲۶ پس از این تغییر سبز شد: Protocol ۱۳۶/۱۳۶، Infrastructure ۱۳/۱۳، E2E ۵/۵ و load اختیاری ۱ skip؛ دوره‌های retention اکنون مصوب و در appsettings منبع ثبت شده‌اند.

- پذیرش فرمان‌های ساده و گروهی و درخواست ارتقای فریمور، رویداد `ApiAudit` در `system_event_logs` می‌سازد. رویداد نوع عملیات، کنتور، شناسه/نتیجهٔ درخواست، نقش و tenant، IP و trace ID را دارد؛ payload فرمان، کلید idempotency، نام فایل و محتوای فایل فریمور را ثبت نمی‌کند.
- E2E هر سه مسیر حساس را بررسی می‌کند: ثبت فرمان خام، فرمان کاتالوگی و firmware؛ همچنین نبودن کلید idempotency و نام فایل ارسالی در پیام audit را assert می‌کند. رد احراز هویت/نقش فقط‌خواندنی نیز برای endpointهای حساس ثبت و در E2E بررسی می‌شود.
- درخواست‌های احراز‌شدهٔ حساس که با HTTP 400 یا 409 رد می‌شوند نیز audit می‌شوند؛ فقط route template، status، نقش/tenant، IP و trace ID ذخیره می‌شوند و بدنه، payload و کلید idempotency وارد رخداد نمی‌شود. E2E رد هدر idempotency مفقود و نبودن دادهٔ درخواست در audit را بررسی می‌کند.
- اجرای کامل Compose در ۱۵ اکتبر ۲۰۲۶: Protocol **۱۳۲/۱۳۲**، Infrastructure **۱۳/۱۳**، E2E **۵/۵** و load اختیاری **۱ skip**. سرویس‌های Worker و PostgreSQL فقط در Compose تست اجرا و بعد متوقف شدند.
- همهٔ mutationهای فعلی API—login موفق/ناموفق، ثبت فرمان تکی/گروهی و firmware—ممیزی می‌شوند؛
- ممیزی E2E tenant boundary اکنون شامل `GET /api/firmware/{id}` و multipart `POST /api/meters/{serial}/firmware` برای meter tenant دیگر است؛ هر دو باید 404 بدهند. اجرای کامل Compose در ۱۵ اکتبر ۲۰۲۶: Protocol **۱۷۱/۱۷۱**، Infrastructure/PostgreSQL **۲۲/۲۲**، E2E **۶ موفق، ۱ بارگذاری اختیاری skip**.

## مرحلهٔ نه — سنجش ظرفیت TCP و تله‌متری (پیشرفت جزئی)

- Compose بار جداگانه با volumeهای `aria-sanjesh-mdm-load-*`، پورت‌های loopback مجزا، سقف ۶۰۰۰ اتصال TCP و idle timeout برابر ۹۰۰ ثانیه ساخته شد. runner پیش از هر اتصال، فقط connection string/host/port/AES ثابت و test-only را می‌پذیرد.
- `MeterLoadTests.Configured_meter_cohort_connects_and_persists_expected_telemetry_reports` در PostgreSQL 17 و WorkerService واقعی cohortهای ۱۰۰۰ تا ۵۰۰۰ کنتوری را می‌سنجد. اندازهٔ cohort، cadence، مدت و concurrency از متغیرهای test-only قابل تنظیم‌اند؛ تعداد گزارش مورد انتظار از profile محاسبه و چاپ می‌شود. active PostgreSQL clients، Npgsql Worker pool metrics و spool depth هر ۲۵۰ms نمونه‌گیری می‌شوند.
- اجرای baseline پس از تنظیم‌پذیرشدن profile در ۱۵ اکتبر ۲۰۲۶: **۱/۱**؛ profile پیش‌فرض ۱۰۰۰/۱۵۰۰/۲۵۰۰ meter با cadence ۵/۱۰/۲۰ ثانیه، concurrency برابر ۴۰ handshake و ۲۵۰ report؛ ۵۰۰۰ اتصال هم‌زمان و ۱۴۵۰۰ گزارش؛ initial handshake **۳۶۲٫۸/s** (p50 **۹۹٫۳ms**، p95 **۱۷۳٫۲ms**)؛ reconnect **۹۵۰۰** با نرخ **۱۳۱٫۱/s** (p50 **۵۷٫۸ms**، p95 **۱۳۵٫۵ms**)؛ ارسال **۱۰۹٫۴/s**؛ چرخهٔ report p50 **۱۲۹۸٫۶ms** و p95 **۱۵۱۴٫۷ms**؛ persist **۸۸٫۳/s**؛ ingest p50 **۵۱۹٫۱ms** و p95 **۹۴۷٫۷ms**؛ drain **۳۱٫۷۱s**؛ peak اتصال DB **۴۴/۳۰۰**؛ peak spool **۹۳۸۴**؛ خطا **۰**. cadence هدف ۲۰ثانیه‌ای در عمل **۷۲٫۴s** شد.
- اجرای غیرپیش‌فرض همان روز برای آزمودن تنظیمات: cohortهای ۵۰۰/۱۰۰۰/۳۵۰۰ با cadence ۱۰/۲۰/۲۰ ثانیه، concurrency برابر ۶۰ handshake و ۳۰۰ report؛ **۱۰۵۰۰ گزارش** بدون خطا؛ schedule **۵۲٫۶s**؛ reconnect **۵۵۰۰**؛ ارسال **۱۱۰٫۲/s**؛ persist **۹۴٫۲/s**؛ cycle p95 **۱۸۱۶٫۸ms**؛ ingest p95 **۹۴۶٫۶ms**؛ drain **۱۶٫۱۵s**؛ peak اتصال DB **۶۳/۳۰۰** و spool **۴۳۸۶**. این profile بار کمتری از baseline دارد و مقایسهٔ مستقیم ظرفیت محسوب نمی‌شود.
- آزمایش هم‌بار با cohortهای پیش‌فرض، concurrency handshake=۱۰۰ و report=۲۵۰: ۱۴۵۰۰ گزارش بدون خطا، schedule **۷۱٫۰s** (در برابر baseline ۷۲٫۴s)، reconnect **۱۳۳٫۷/s**، report cycle p95 **۱۶۴۶٫۳ms**، persist **۸۶٫۱/s**، peak اتصال DB **۹۶/۳۰۰** و spool **۹۶۰۱**. افزایش concurrency handshake cadence را عملاً حل نکرد.
- آزمایش هم‌بار handshake=۱۰۰ و report=۴۰۰: schedule **۶۸٫۶s**، اما report cycle p95 به **۲۳۱۰٫۷ms** رسید؛ persist **۸۳٫۸/s**، peak اتصال DB **۱۰۲/۳۰۰** و spool **۱۰۶۸۶**. خطا صفر بود، ولی ازدحام گزارش و بار DB بیشتر شد؛ این تنظیم به‌عنوان راه‌حل ظرفیت انتخاب نشد.
- آزمایش هم‌بار handshake=۱۰۰ و report=۵۰۰ در Compose load جدا: ۵۰۰۰ نشست و **۱۴۵۰۰ گزارش**، خطا صفر؛ schedule **۷۰٫۱s** در برابر هدف ۲۰s، report cycle p95 **۲۹۱۹٫۲ms**، persist **۸۱٫۶/s**، peak DB **۱۰۲/۳۰۰** و spool **۱۱۰۰۰**. نسبت به concurrency=۴۰۰ کندتر شد؛ نقطهٔ خطا/سقف اتصال پیدا نشد، اما افت کارایی روشن است و ظرفیت توافق‌شده تعیین نشده است.
- بهینه‌سازی مسیر persist در ۱۵ اکتبر ۲۰۲۶: بررسی شناسه‌ها و کلیدهای legacy به query دسته‌ای و بارگذاری aggregationهای ساعت/روز/ماه به سه query دسته‌ای تغییر کرد؛ تست PostgreSQL replay و جداسازی device/time را پوشش می‌دهد. پس از تغییر، همان profile handshake=۱۰۰/report=۵۰۰، با ۵۰۰۰ نشست و ۱۴۵۰۰ گزارش، بدون خطا اجرا شد: schedule **۷۲٫۳s**، cycle p95 **۴۱۶۰٫۸ms**، persist **۱۲۶٫۰/s**، drain **۶٫۷۸s**، peak DB **۱۰۲/۳۰۰**، spool **۴۵۸۷**. در مقایسه با اجرای قبلی هم‌بار، نرخ persist حدود **۵۴٪** بهتر و drain بسیار کوتاه‌تر شد، ولی p95 چرخه بدتر شد و schedule همچنان از هدف ۲۰s فاصله دارد؛ بهبود محدود به تخلیهٔ backlog است و کارایی کل چرخه تضمین نشده است.
- exporter Prometheus برای `System.Diagnostics.Metrics` به WorkerService اضافه شد. `/metrics` به‌صورت پیش‌فرض route نمی‌شود؛ فعال‌سازی نیازمند `Observability:MetricsEnabled=true` و `Observability:MetricsBearerToken` مستقل با حداقل ۳۲ بایت است. E2E هم token نامعتبر و هم شکل uppercase/trailing-slash مسیر را رد می‌کند و scrape با token test-only، gauge `telemetry_spool_records` و Npgsql connection count/max را می‌بیند؛ pool label نام ثابت دارد و password در خروجی نیست. حد alert هنوز تعریف نشده است.
- نمونه‌برداری یک‌ثانیه‌ای قبلی با profile پیش‌فرض (runner ۵۲ نمونه، Worker ۵۴ و PostgreSQL ۵۶): peak CPU runner **۲۸۷٫۷۹٪**، Worker **۲۳۸٫۱۱٪** و PostgreSQL **۱۵۲٫۵۰٪**؛ peak RAM runner **۵۳۴٫۳MiB**، Worker **۲۳۵٫۸MiB** و PostgreSQL **۱۷۷٫۷MiB**. درصد CPU می‌تواند از ۱۰۰٪ بیشتر شود چون به چند هسته نسبت داده می‌شود. Compose بار سقف PostgreSQL را فقط در تست از پیش‌فرض ۱۰۰ به ۳۰۰ تغییر می‌دهد؛ این عدد تنظیم production نیست.
- نمونه‌گیری pool زیر load با scrape هر ۲۵۰ms انجام شد: در دو اجرای report concurrency=۵۰۰، سقف پیش‌فرض ۱۰۰ به peak **۹۹/۱۰۰** used رسید؛ سقف test-only برابر ۲۰۰، peak **۱۰۱/۲۰۰** شد. schedule **۷۰٫۴/۷۱٫۴s**، cycle p95 **۳۰۸۰٫۹/۲۹۸۹٫۸ms** و persist **۱۲۸٫۴/۱۳۰٫۱/s** بود؛ دو اجرای منفرد بهبود معناداری از افزایش سقف نشان ندادند و برای توصیهٔ تنظیم production کافی نیستند.
- اجرای report concurrency=۱۰۰۰ در ۱۵ اکتبر ۲۰۲۶: ۵۰۰۰ نشست هم‌زمان و ۱۴۵۰۰ گزارش بدون خطا؛ handshake اولیه **۳۰۵٫۲/s** (p50 **۱۰۸٫۱ms**، p95 **۲۵۱٫۸ms**)، reconnect **۹۵۰۰** با نرخ **۱۳۵٫۰/s** (p50 **۶۷٫۰ms**، p95 **۹۹٫۳ms**)، ارسال **۱۳۴٫۴/s**، report cycle p50 **۵۰۶۴٫۶ms** و p95 **۵۵۱۷٫۴ms**، persist **۱۲۲٫۴/s**، ingest p50 **۴۴۷٫۸ms** و p95 **۹۲۳٫۵ms**، drain **۱۰٫۶۲s**، peak اتصال DB **۴۴/۳۰۰**، pool Worker **۴۲/۱۰۰** و peak spool **۵۵۰۰**. schedule هدف ۲۰ثانیه‌ای **۷۰٫۴s** شد. اجرای منفرد با خطای صفر، ظرفیت پایدار یا رعایت cadence را ثابت نمی‌کند.
- تکرار کنترل‌شدهٔ profile baseline در ۱۵ اکتبر ۲۰۲۶، سه اجرای سریالی و volumeهای تازه در هر run: هر بار ۵۰۰۰ اتصال/۱۴۵۰۰ گزارش و **صفر خطا**؛ schedule به‌ترتیب **۷۱٫۷/۶۹٫۰/۷۲٫۴s** (میانگین **۷۱٫۰s**)، report cycle p95 برابر **۱۵۸۳٫۱/۱۴۶۲٫۸/۱۵۳۵٫۴ms** (میانگین **۱۵۲۷٫۱ms**)، persist برابر **۱۲۹٫۷/۱۳۵٫۱/۱۲۸٫۵/s** (میانگین **۱۳۱٫۱/s**)، drain **۵٫۷۸/۵٫۵۸/۵٫۲۷s**، peak اتصال DB در هر سه **۴۴**، Worker pool **۳۴–۴۱/۱۰۰** و peak spool **۴۰۹۷–۴۱۰۰** بود. schedule همچنان بیش از سه برابر هدف ۲۰s است؛ سه run تکرارپذیری کوتاه‌مدت همین profile را نشان می‌دهد و ظرفیت پایدار یا SLO را اثبات نمی‌کند.
- سنجش اثر handshake concurrency و pool در ۱۵ اکتبر ۲۰۲۶، هر دو با ۵۰۰۰ اتصال/۱۴۵۰۰ گزارش و report concurrency=۲۵۰: با handshake=۱۰۰ و pool=۱۰۰، schedule **۷۳٫۳s**، cycle p95 **۲۳۹۸٫۶ms**، persist **۱۲۳٫۵/s**، peak DB **۱۰۳** و Worker pool **۱۰۰/۱۰۰** بود؛ اجرای همسان با سقف pool=۳۰۰ به schedule **۷۰٫۵s**، cycle p95 **۱۵۶۶٫۶ms**، persist **۱۳۰٫۸/s**، peak DB **۱۰۴** و Worker pool **۹۹/۳۰۰** رسید. هر دو بدون خطا بودند. CPU peak در run دوم runner/Worker/PostgreSQL برابر **۹۳٫۰۳٪/۹۶٫۷۳٪/۹۳٫۲۲٪** و RAM برابر **۵۵۶٫۲/۹۱٫۹/۷۰٫۰MiB** بود؛ افزایش pool گزارش‌دهی را بهتر کرد، اما cadence را به هدف ۲۰s نزدیک نکرد. دو run برای تعیین SLO یا اثبات گلوگاه CPU کافی نیستند؛ profiling و اجرای طولانی‌تر باقی است.
- اجرای دو‌دقیقه‌ای اولیه روی ۵۰۰۰ meter و ۳۹٬۸۰۰ گزارش مورد انتظار، با handshake/report=100/250، هنگام ارسال گزارش‌های due به سقف ۳۰۰ثانیه‌ای test harness رسید؛ اجرای ۳۶٬۸۰۰گزارشی با handshake/report=40/250 نیز هنگام reconnect timeout شد. timeout کلی load runner اکنون با `TEST_METER_LOAD_TIMEOUT_SECONDS` تا ۹۰۰ ثانیه قابل‌تنظیم است و از سقف ۳۰۰ثانیه‌ای هر instance simulator جدا نگه داشته می‌شود.
- تکرار profile ۱۲۰ثانیه‌ای پس از افزایش timeout کلی به ۶۰۰ ثانیه همهٔ **۳۹٬۸۰۰/۳۹٬۸۰۰** گزارش را با خطای صفر ذخیره کرد: ۵۰۰۰ meter، cohortهای ۱۰۰۰/۱۵۰۰/۲۵۰۰، cadence ۵/۱۰/۲۰s، handshake اولیه **۳۳۷٫۱/s**، reconnect **۳۴٬۸۰۰** با نرخ **۱۲۹٫۷/s**، ارسال **۱۳۰٫۶/s**، persist **۱۲۷٫۶/s**، cycle p95 **۲۰۸۸٫۵ms**، ingest p95 **۹۵۵٫۱ms**، drain **۷٫۲۱s**، schedule **۲۶۸٫۴s**، peak DB **۱۰۳/۳۰۰**، Worker pool **۱۰۰/۱۰۰** و peak spool **۵۹۸۹**. طی ۶۸۲ نمونه CPU/RAM runner **۹۱٫۰۵٪/۹۸٫۳MiB**، Worker **۹۹٫۶۸٪/۷۲٫۷MiB** و PostgreSQL **۹۸٫۸۹٪/۳۸٫۵MiB** بود. cadence هدف ۱۲۰s محقق نشد؛ این یک profile آزمایشی است، نه SLO یا ظرفیت تضمین‌شده.
- اجرای profile پیش‌فرض روی ۵۰۰۰ meter، duration=60s و handshake/report=100/250 همهٔ **۳۳٬۵۰۰** گزارش را بدون خطا persist کرد؛ reconnect **۱۳۶٫۶/s**، ارسال **۱۳۵٫۴/s**، persist **۱۳۲٫۲/s**، report p95 **۱۸۲۵٫۶ms** و schedule واقعی **۲۰۸٫۷s** بود. DB **۱۰۳** اتصال و pool Worker **۱۰۰/۱۰۰** را دید؛ spool peak **۴۶۹۴**. از ۵۹۵ نمونه، CPU اوج runner/Worker/PostgreSQL **۹۹٫۱۱٪/۹۸٫۲۶٪/۹۹٫۰۷٪** و RAM **۶۵٫۴/۹۶٫۰/۴۱٫۲MiB** بود. این یک run کوتاه روی این میزبان است و ظرفیت پایدار یا SLO production را ثابت نمی‌کند.
- load harness تستی برای profileهای تا ۱۸۰ ثانیه و ۱۰۰٬۰۰۰ گزارش گسترش یافت. اجرای ۱۵ اکتبر ۲۰۲۶ با ۵۰۰۰ meter، cadence هدف ۵/۱۰/۲۰s و duration=۱۸۰s، تعداد **۹۰٬۵۰۰/۹۰٬۵۰۰** گزارش را بدون خطا ثبت کرد؛ mixed-rate schedule واقعی **۶۵۴٫۰s**، initial handshake **۲۳۴٫۰/s** (p50 **۱۵۲٫۶ms**، p95 **۲۷۷٫۹ms**)، reconnect **۸۵٬۵۰۰** با نرخ **۱۳۰٫۷/s**، گزارش **۱۳۱٫۳/s**، cycle p95 **۱۹۶۸٫۹ms**، persist **۱۳۰٫۰/s**، ingest p95 **۹۴۵٫۵ms**، drain **۶٫۵۲s**، peak DB **۴۴**، pool Worker **۴۲/۱۰۰** و spool **۵۱۰۰** بود. از ۱۴۸۳ نمونه، CPU/RAM اوج runner **۹۱٫۳۷٪/۵۹٫۸MiB**، Worker **۹۹٫۷۲٪/۹۸٫۸MiB** و PostgreSQL **۹۹٫۴۶٪/۸۹٫۵MiB** ثبت شد. cadence هدف محقق نشد؛ این profile ظرفیت production یا SLO نیست.
- مرحلهٔ نه باز است: تکرار profileهای طولانی‌تر و بارهای متنوع، مرحله‌بندی دقیق برای رعایت cadence، نقطهٔ اشباع PostgreSQL، سری زمانی بلندمدت CPU/RAM و تحلیل pool در profileهای بیشتر باقی است. fault زیر بار شامل pause ده‌ثانیه‌ای PostgreSQL در پایان ingest پوشش داده شد؛ این سناریو جای outage طولانی، fault وسط reconnect یا پیدا کردن سقف اشباع را نمی‌گیرد. guard آزمایشی report concurrency تا ۱۰۰۰ را می‌پذیرد؛ این عدد حد سرور یا ظرفیت تأییدشده نیست.
- **به‌روزرسانی ۲۰ نوامبر ۲۰۲۶:** suite کامل ایزوله روی checkout فعلی موفق شد (Protocol ۱۸۲/۱۸۲، Infrastructure ۵۹/۵۹، E2E ۱۴ پاس و ۱ بار اختیاری skip). آزمون بار ۱۰۰۰ کنتور، ۱۰۰۰ اتصال هم‌زمان و ۵۰۰۰ گزارش را با صفر خطا ثبت کرد، اما cadence هدف ۲۰s در عمل ۸۰٫۸s شد (persist ۴۵٫۲/s، cycle p95 برابر ۴۷۴۷ms، ingest p95 برابر ۹۶۶ms). CPU peak runner/Worker/PostgreSQL برابر ۹۶٫۶۵٪/۹۷٫۹۵٪/۹٫۹۸٪ بود. آزمون ۵۰۰۰ کنتور همان روز هنگام گزارش دوره‌ای به timeout harness برابر ۳۰۰s رسید و LOAD_RESULT کامل نداشت؛ ظرفیت ۵۰۰۰ در این run تأیید نشد. پس از تعیین cadence واقعی و SLO باید آزمون کارایی دوباره profile شود.

## به‌روزرسانی ۱۸ اکتبر ۲۰۲۶ — آزمون نهایی retry فرمان

- مرحلهٔ شش از نظر پیاده‌سازی و آزمون محلی تکمیل است: E2E از API احراز‌شده فرمان read می‌فرستد، TCP را باز و ساکت نگه می‌دارد، چهار ارسال با فاصلهٔ ۳۰ تا ۴۰ ثانیه و session/sequence ثابت را بررسی می‌کند، سپس پاسخ دیررس معتبر را پس از Timeout می‌فرستد.
- پاسخ دیررس در log سرور با `Ignoring late command response ... FinalStatus=Timeout` ثبت شد؛ API پس از دریافت آن همچنان Timeout، چهار attempt و responsePayload تهی گزارش کرد. اتصال پس از چهارمین تلاش توسط سیاست idle عادی مدیریت شد.
- اجرای کامل `docker compose -p aria-sanjesh-mdm-test -f docker-compose.test.yml up --build --abort-on-container-exit --exit-code-from test-runner`: Protocol **۱۷۳/۱۷۳**، Infrastructure/PostgreSQL **۳۴/۳۴**، E2E **۶ موفق، ۱ آزمون بار اختیاری skip**؛ exit code صفر. سرویس‌ها متوقف شدند و volume آزمایشی حفظ شد.
- معیارهای عملیاتی مرحلهٔ شش و مراحل بعدی، از جمله سنجش با کنتور واقعی/برد مرجع، vectorهای مستقل پروتکل و ظرفیت/SLO، همچنان نیازمند evidence جدا هستند؛ این اجرای محلی، آزمون عملیاتی روی VPS یا کنتور واقعی نیست.

## به‌روزرسانی ۲۷ اکتبر ۲۰۲۶ — تکمیل قرارداد OpenAPI مشترکین و مناطق

- مسیرهای عملیاتی `subscribers`, `subscriptions` و `operating-units` که پیش‌تر در endpointهای WorkerService پیاده بودند اما در OpenAPI ثبت نشده بودند، اکنون مستند شده‌اند؛ شامل پارامترهای جست‌وجو/صفحه‌بندی، مدل‌های درخواست و پاسخ، و وضعیت‌های مجوز، اعتبارسنجی، نبود منبع و تعارض.
- پاسخ واقعی و فیلدهای DTO با کد تطبیق داده شد؛ فهرست مشترکین آرایهٔ محدودشده با `limit/offset` است، نه envelope دارای total. پاسخ PUT مشترک نیز schema جدا دارد چون endpoint اشتراک‌های تو در تو را در پاسخ ویرایش برنمی‌گرداند.
- اعتبارسنجی محلی: YAML با PyYAML parse شد؛ تمام `$ref`های محلی resolve شدند؛ ۶ path گروه مشترکین/اشتراک/واحد بهره‌برداری در سند پیدا شدند. آزمون برنامه اجرا نشد چون تغییر این مرحله مستندسازی قرارداد بود.
- شاخهٔ مرحله: `api/v1-openapi-operational-units-subscribers`، commit `45716a7`.

## به‌روزرسانی ۲۷ اکتبر ۲۰۲۶ — جهت معماری چندمدلی/چندپروتکلی

- تصمیم کاربر ثبت شد: نسخهٔ جاری برای کنتور الکترومغناطیسی تکمیل شود و بعداً اولتراسونیک افزوده شود؛ پایهٔ فعلی باید این توسعه را ممکن کند.
- مرز طراحی میان Device، مدل/فناوری، پروفایل پروتکل، capability و ماژول/مسیر ارتباط تعریف شد. پروتکل فعال و تنها پروفایل این نسخه الکترومغناطیسی V0.3 می‌ماند؛ adapter و روش انتخاب پروتکل دوم پس از دریافت مستندات معتبر افزوده می‌شود.
- در زمان ثبت این تصمیم، migration، مدل‌های EF/API یا registry در کد پیاده نشده بودند؛ وضعیت پیاده‌سازی پایه در به‌روزرسانی ۲۷ اکتبر زیر آمده است.
- شاخهٔ مرحله: `architecture/meter-model-protocol-foundation`.

## به‌روزرسانی ۲۷ اکتبر ۲۰۲۶ — مدل مرجع کنتور و پروفایل‌های قابل توسعه

- شاخهٔ جاری: `architecture/device-model-capability-schema`، مبتنی بر `architecture/meter-model-protocol-foundation`.
- `DeviceModel` و `DeviceModelCapability` به مدل EF اضافه شدند. migration `20261027160000_AddDeviceModels` جدول‌های مدل و capability را می‌سازد، پروفایل الکترومغناطیسی V0.3 را ثبت می‌کند، sequence شناسه را همگام می‌کند و همهٔ کنتورهای موجود را به آن نسبت می‌دهد. رابطهٔ مدل برای هر کنتور اجباری است.
- API جدید `GET /api/v1/meter-models` (و alias قدیمی `/api/meter-models`) فقط مدل‌های فعال و دارای پیاده‌سازی پروتکل را نشان می‌دهد. `POST /api/v1/meters` در نبود modelCode پروفایل الکترومغناطیسی را می‌گیرد و پروفایل ثبت‌شده اما پشتیبانی‌نشده را رد می‌کند. پاسخ کنتور metadata مدل، فناوری، پروفایل و capabilityها را دارد.
- capabilityها عمداً seed نشده‌اند؛ تا وقتی نگاشتشان به مرجع معتبر تأیید نشود، API فهرست خالی می‌دهد. این کار ادعای پشتیبانی نادرست نمی‌سازد.
- اعتبارسنجی: build سرویس Worker و پروژهٔ E2E با ۰ هشدار/خطا؛ آزمون snapshot و سه آزمون migration (schema، ارتقای legacy، ایمنی migration) در PostgreSQL disposable چهار از چهار موفق؛ آزمون E2E ثبت/فهرست/انتساب tenant و رد پروفایل پشتیبانی‌نشده یک از یک موفق. readiness محلی HTTP 200 بود.
- یک خطای tracking در ثبت کنتور رفع شد: مدل خوانده‌شدهٔ `AsNoTracking` پیش از اتصال به دستگاه attach می‌شود تا EF دوباره پروفایل را درج نکند.
- در این تاریخ registry/adapter مستقل هنوز پیاده نشده بود؛ به‌روزرسانی ۲۸ اکتبر پیاده‌سازی آن را ثبت می‌کند. parser/builder فعلی همان الکترومغناطیسی V0.3 است.
- محیط اجرای این اعتبارسنجی فقط Compose/PostgreSQL disposable محلی و Worker روی loopback بود؛ هیچ VPS یا دیتابیس عملیاتی استفاده نشد.

## به‌روزرسانی ۲۸ اکتبر ۲۰۲۶ — مرز registry/adapter پروتکل

- شاخه: `architecture/electromagnetic-protocol-adapter`؛ بر پایهٔ `architecture/device-model-capability-schema`.
- قرارداد `IMeterProtocolAdapter`، interface جداگانهٔ `IProtocolFrameParser`، registry با resolve دقیق بر اساس `ProtocolProfileCode` و adapter `iranian-electromagnetic-v0.3` اضافه شد. انتخاب listener از `Protocol:ProfileCode` است؛ مقدار پیش‌فرض V0.3 فعلی است و پروفایل ثبت‌نشده با خطای روشن رد می‌شود.
- adapter همان `FrameParser` و `ProtocolBuilder` موجود را ارائه می‌دهد؛ مسیر TCP و `FrameDispatcher` هر دو سرویس‌های parse/build را از adapter resolve می‌کنند. الگوریتم یا wire format تغییر نکرده است. سازوکار انتخاب پروتکل اولتراسونیک پیش از handshake هنوز باز است و این registry به‌تنهایی پشتیبانی آن را اعلام نمی‌کند.
- آزمون‌ها: کل `WaterMeterServer.Protocol.Tests`، شامل آزمون‌های جدید registry و مقایسهٔ parse با vector رسمی و build با vector مرجع فریم firmware، **۱۸۲ از ۱۸۲ موفق**؛ WorkerService build با **۰ هشدار و ۰ خطا**.
- آزمون registry برای پروفایل ناشناخته و ثبت تکراری، خطای صریح را تأیید می‌کند. هیچ profile یا capability اولتراسونیک اضافه نشده است.
- کارهای باز معماری: انتخاب adapter دستگاه در سامانهٔ چندپروفایلی پس از تعیین سیگنال معتبر handshake؛ مدل ارتباطی Gateway/DCU/ماژول؛ آزمون عملی کنتور واقعی. نگاشت capabilityهای فرمان مدل V0.3 در به‌روزرسانی بعدی همین سند آمده است.

## به‌روزرسانی ۲۸ اکتبر ۲۰۲۶ — capabilityهای فرمان مدل الکترومغناطیسی

- شاخهٔ مرحله: `architecture/electromagnetic-meter-capabilities`، بر پایهٔ `architecture/electromagnetic-protocol-adapter`.
- capability فرمان با شناسهٔ پایدار `command.{read|write|record}.0xNNNN` تعریف شد. migration جدید ۳۳ ترکیب read/write/record موجود در کاتالوگ فرمان فعلی را فقط به مدل عمومی الکترومغناطیسی V0.3 می‌دهد؛ برای مدل‌های دیگر چیزی فرض نمی‌شود.
- هنگام ثبت فرمان، قابلیت مدلِ همان کنتور دوباره در دیتابیس خوانده و بررسی می‌شود. کاتالوگ API همچنان نمای کلی را نشان می‌دهد، اما نبود capability در مدل باعث رد درخواست پیش از ثبت در صف می‌شود. پاسخ‌های مدل/کنتور همان capabilityهای ذخیره‌شده را عرضه می‌کنند.
- مرجع رفتار اجرایی، اشیاء و modeهای پیاده‌سازی‌شده در `CommandObjectCatalog` است؛ مرجع توضیحات داده و ویژگی‌های Remote، فایل Word پروتکل V0.3 با تقدم بر XLSX است. اختلاف‌های مستند قبلی دربارهٔ 70F4/70F5 بدون تغییر مجوز نوشته باقی مانده‌اند؛ capabilityهای درج‌شده صرفاً modeهای فعلی API را بیان می‌کنند.
- آزمون‌های این مرحله migration/seed مدل پیش‌فرض و رد فرمان برای مدل بدون capability را با PostgreSQL disposable بررسی می‌کنند. هیچ فریم شبکه‌ای، parser، adapter، retry یا رفتار TCP در این مرحله تغییر نمی‌کند.

## به‌روزرسانی ۲۸ اکتبر ۲۰۲۶ — کاتالوگ فرمان محدود به مدل کنتور

- شاخهٔ مرحله: `api/model-aware-command-catalog`، بر پایهٔ `architecture/electromagnetic-meter-capabilities`.
- `GET /api/v1/command-catalog?serialNumber=...` اکنون عملیات و modeهای همان مدل را برمی‌گرداند؛ بدون سریال، پاسخ عمومی قبلی حفظ شده است. query کنتور را با همان scope Tenant کاربر می‌خواند و برای سریال نامعتبر 400 و کنتور خارج از scope 404 می‌دهد.
- کاتالوگ محدودشده، object فاقد capability و modeهای غیرمجاز را حذف می‌کند و عملیات read/write/record را از modeهای موجود می‌سازد. firmware فقط برای مدل‌های دارای پروتکل پشتیبانی‌شده در پاسخ محدودشده می‌آید.
- آزمون E2E به‌روزرسانی شد تا مدل دارای capability صرفاً read را از مدل کامل جدا کند و عدم افشای کاتالوگ کنتور Tenant دیگر را بررسی کند. نمایش مقدار فعلی تنظیمات همچنان از مسیر فرمان async و پاسخ خام همان درخواست انجام می‌شود؛ این endpoint کاتالوگ قابلیت است، نه cache تنظیمات کنتور.

## به‌روزرسانی ۲۸ اکتبر ۲۰۲۶ — نمایش مقادیر تنظیمات خوانده‌شده

- شاخهٔ مرحله: `api/meter-settings-readable-state`، بر پایهٔ `api/model-aware-command-catalog`.
- `GET /api/v1/meters/{serialNumber}/settings` و alias `/api/...` آخرین پاسخ موفق فرمان read را برای هر شیء تنظیماتی پشتیبانی‌شده برمی‌گرداند. خواندن منبع با Tenant/Operating Unit scope انجام می‌شود؛ کنتور خارج از محدوده 404 می‌دهد.
- فعلاً فقط `enum`، `uint16` و متن ASCII با طول تعریف‌شده در کاتالوگ decode می‌شوند. پاسخ ردشده، خراب، ناقص، نوع ناشناخته و شیء کلید امنیتی `0x0067` عرضه نمی‌شود؛ payload خام پروتکل نیز در پاسخ این endpoint نیست.
- این نسخه از تاریخچهٔ فرمان موفق به‌عنوان منبع آخرین مقدار استفاده می‌کند و schema/cache مستقل برای تنظیمات، freshness policy، واحدها/معنای بومی enumها و decoder تمام objectهای V0.3 ندارد؛ بنابراین مرحلهٔ تنظیمات همچنان پایه‌ای است.
- آزمون E2E به پاسخ تأییدشدهٔ شیر و 404 برای کنتور خارج از Tenant افزوده شد. fixture آزمون واحد بهره‌برداری و عضویت کاربر را تنظیم می‌کند تا با محدودسازی منطقه‌ای موجود سازگار باشد؛ فهرست کنتورها نیز به envelope فعلی `items` تکیه می‌کند. WorkerService و پروژهٔ E2E هر دو build شدند (۰ warning، ۰ error)، OpenAPI YAML parse شد و آزمون هدفمند Compose با PostgreSQL/Worker ایزوله **۱/۱ موفق** شد. محیط موقت و volumeهای مختص اجرا پس از آزمون حذف شدند.

## به‌روزرسانی ۲۸ اکتبر ۲۰۲۶ — cache مستقل تنظیمات و decoderهای صریح

- شاخهٔ مرحله: `api/meter-settings-snapshot-cache`، بر پایهٔ `api/meter-settings-readable-state`.
- جدول مستقل `device_setting_snapshots` با کلید مرکب کنتور/شناسهٔ شیء اضافه شد. فقط پاسخ read موفق و منطبق cache را upsert می‌کند؛ payload اصلی، نوع decodeشده، JSON مقدار و زمان مشاهده ذخیره می‌شوند. `/meters/{serialNumber}/settings` اکنون از همین cache می‌خواند و به اسکن تاریخچهٔ فرمان وابسته نیست.
- decoderهای صریح برای ساعت BCD، مقصد IPv4/port، ماسک رفتار، فاصلهٔ freeze، زمان شروع بارگذاری، DST، حالت شیر، ضریب پیک و متن ASCII با طول ثابت اضافه شدند. کلید امنیتی `0067H` ذخیره/نمایش داده نمی‌شود. بیت‌های رزروشدهٔ ماسک فقط به‌شکل hex گزارش می‌شوند؛ واحد interval در `B061H` تعیین نشده و فقط `intervalCode` حفظ می‌شود. اشیای فاقد decoder صریح فعلاً snapshot نمی‌شوند.
- اعتبارسنجی: WorkerService build با ۰ warning/error؛ آزمون decoder **۱۰/۱۰**؛ آزمون E2E هدفمند Compose با PostgreSQL/Worker تازه **۱/۱** (migration، ذخیره snapshot، پاسخ API، tenant boundary)؛ OpenAPI parse و `git diff --check`.
- در اجرای E2E یک mismatch نوع پارامتر Npgsql پیدا و اصلاح شد. سپس اجرای clean روی volume تازه سبز شد. Compose و volumeهای صرفاً آزمایشی پس از بررسی جمع شدند.
- باقی‌مانده: decoder برای همهٔ objectهای تنظیماتی و مقادیر composite، تعریف واحد/نمایش انسانی کامل، cache invalidation/تازگی قراردادی، و سیاست نگه‌داری snapshotها.

## به‌روزرسانی ۲۹ اکتبر ۲۰۲۶ — پوشش decoderهای تنظیمات و ورودی معماری

- کاتالوگ فعال V0.3 را با decoderها تطبیق دادیم: تمام objectهای تنظیماتی که قابلیت read دارند fixture decoder دارند؛ objectهای telemetry/record خارج از تنظیمات‌اند و `0067H` فقط write-enabled است و نباید از meter خوانده یا cache شود. آزمون قراردادی جدید این پوشش را برای objectهای فعلی نگه می‌دارد.
- freshness/حداکثر عمر مقدار و retention snapshot هنوز تصمیم نشده‌اند؛ endpoint زمان مشاهده را می‌دهد، اما مقدار کهنه را با آستانهٔ حدسی حذف یا پنهان نمی‌کند.
- مرور PDF معماری نشان داد IoT Gateway Module نرم‌افزاری، ورودی TCP/UDP و route به queueهای داخلی را در سطح بلوکی مشخص می‌کند. PDF تعیین نمی‌کند که DCU یک تجهیز فیزیکی است یا همان Gateway، کنتورها از مسیر آن transparent هستند یا تجمیع‌شده، و فرمان چگونه route می‌شود. این تمایز و ورودی‌های لازم در `docs/architecture/meter-model-protocol-extensibility-fa.md` ثبت شد.
- انتخاب پروتکل دوم در handshake همچنان به discriminator/نسخهٔ handshake و قاعدهٔ برخورد آن با `DeviceModel.ProtocolProfile` نیاز دارد. تا دریافت مرجع رسمی، parser انتخابی و fallback جدیدی اضافه نشده است.

## به‌روزرسانی ۲۹ اکتبر ۲۰۲۶ — محدودهٔ جاری: تکمیل API الکترومغناطیسی V0.3

- طبق تصمیم کاربر، معیار پایان کار جاری تکمیل API و جریان‌های عملیاتی الکترومغناطیسی V0.3 است؛ اولتراسونیک فقط پس از آن وارد مرحلهٔ جدا می‌شود. انتخاب handshake اولتراسونیک مانع تحویل نسخهٔ الکترومغناطیسی نیست. مدیریت کامل Gateway/DCU در نیازمندی V1 صریحاً خارج از محدوده است.
- شاخهٔ `api/electromagnetic-v03-completion` آغاز شد. شکاف V1 در انتساب کنتور رفع شد: مختصات در محدودهٔ مختصات جغرافیایی بررسی و اگر واحد مرز Polygon داشته باشد، نقطه باید داخل آن (و بیرون حفره‌ها) باشد.
- اعتبارسنجی E2E در Compose مستقل با PostgreSQL و Worker تستی: `Meter_provisioning_listing_assignment_and_tenant_scope_work`، **۱/۱ موفق**؛ داخل مرز پذیرفته و بیرون مرز رد شد. OpenAPI YAML parse و `git diff --check` موفق شدند.
- API کنتور اکنون مرجع 2G/4G/NB-IoT، ثبت و اعتبارسنجی ICCID، ویرایش مدل الکترومغناطیسی و وضعیت را دارد؛ assignment مکانی/اشتراک مسیر مستقل خود را حفظ کرده است. migration فیلد نوع ماژول اضافه شد. build سرور موفق و E2E هدفمند `Meter_provisioning_listing_assignment_and_tenant_scope_work` با نتیجهٔ 1/1 موفق است.
- فهرست کنتورها برای جدول فرانت با جست‌وجوی شماره/نام مشترک/شماره اشتراک و فیلتر واحد، مشترک، ماژول و «اخیراً دیده‌شده» گسترش یافت؛ پاسخ نیز نام مشترک/واحد، وضعیت اخیر با آستانهٔ صریح، snapshot قرائت و کد هشدارهای فعال را می‌دهد. آزمون E2E این داده‌ها و جست‌وجوی مشترک را پوشش می‌دهد؛ همان آزمون هدفمند 1/1 موفق شد.
- اجرای همهٔ E2Eهای غیر بار با نقش‌های مورد انتظار هر گروه انجام شد و در اعتبارسنجی نهایی ۲۹ اکتبر دوباره سبز شد: آزمون‌های کنتور/داشبورد/مشترک/واحد با SystemAdministrator **۲/۲ موفق** و آزمون‌های فرمان/TCP با TenantOperator **۶/۶ موفق**. اجرای یک‌باره با یک نقش مناسب نبود و یک بار نیز rate limit ورود تست را قطع کرد؛ جداسازی دو پروفایل این ناسازگاری تست را برطرف کرد.
- آستانهٔ اتصال اخیر اکنون از تنظیم اختیاری `Dashboard:RecentlySeenWithinMinutes` قابل پیکربندی است؛ اگر query `recentWithinMinutes` ارسال نشود، هم داشبورد و هم فهرست کنتورها مقدار سرور را به کار می‌برند. E2E با مقدار تنظیمی ۴۵ دقیقه این fallback را در هر دو مسیر تأیید کرد. این مقدار فقط فاصلهٔ زمانی LastSeen را نشان می‌دهد، نه نشست TCP زنده.
- تست بار تازه در Compose و volumeهای مستقل، **۲۹ اکتبر ۲۰۲۶**: ۵٬۰۰۰ اتصال هم‌زمان، ۱۴٬۵۰۰ گزارش مورد انتظار/ثبت‌شده، **۰ خطا**؛ نرخ برقراری اتصال ۳۰۸.۲ در ثانیه، p95 دست‌دهی ۲۲۷.۲ms، نرخ ماندگار ثبت ۱۲۵.۷ گزارش/ثانیه، p95 چرخهٔ گزارش ۱٬۵۶۲.۸ms، اوج ۴۴ اتصال DB و عمق اوج spool برابر ۴٬۰۸۱. پروفایل مخلوط ۲۰ ثانیه‌ای در عمل ۷۱.۳ ثانیه طول کشید؛ این یک سنجش است، نه SLO توافق‌شده. کانتینرها و volumeهای همین اجرا پس از تست حذف شدند؛ دیتابیس قدیمی تست بار دست‌نخورده ماند.
- تکرار تست بار روی commit فعلی، **۲ نوامبر ۲۰۲۶**: ۵٬۰۰۰ اتصال هم‌زمان، ۱۴٬۵۰۰ گزارش مورد انتظار/ثبت‌شده، **۰ خطا**؛ نرخ برقراری اتصال ۲۲۸.۵ در ثانیه، p95 دست‌دهی ۳۴۳.۹ms، نرخ ثبت ۱۰۹.۴ گزارش/ثانیه، p95 چرخهٔ گزارش ۲٬۰۳۰.۴ms، اوج ۴۵ اتصال DB و عمق اوج spool برابر ۴٬۱۰۰. پروفایل ۲۰ ثانیه‌ای ۸۶.۲ ثانیه طول کشید. اجرا فقط روی PostgreSQL و volumeهای تازهٔ محلی بود و پس از آن همان منابع پاک شدند. نسبت به اجرای ۲۹ اکتبر throughput پایین‌تر بود؛ این اختلاف، بدون تکرارهای بیشتر و SLO مصوب، مبنای نتیجه‌گیری دربارهٔ regression یا پذیرش ظرفیت نیست.
- بررسی performance روی VPS تست موجود، **۲ نوامبر ۲۰۲۶**: Worker با image `20261018` و وضعیت healthy بود؛ منابع میزبان ۲ vCPU و ۱٫۹GiB RAM، سقف Worker برابر ۱۰۰ اتصال است و سرویس‌های دیگر نیز روی میزبان فعال‌اند. روی endpoint فقط‌خواندنی `/readyz` تعداد ۵۰۰ درخواست با concurrency=10 اجرا شد: ۵۰۰ پاسخ HTTP 200، صفر خطا، نرخ ۷۴۹٫۵ درخواست/ثانیه، p50 برابر ۱۱٫۶۵ms، p95 برابر ۲۰٫۴۵ms و بیشینه ۸۵٫۶۳ms. مصرف پس از آزمون Worker حدود ۱۰٫۷٪ CPU و ۱۷۲MiB RAM بود. این benchmark تنها مسیر readiness/API و وابستگی DB را می‌سنجد؛ چون image VPS از نسخهٔ فعلی شاخه قدیمی‌تر است، نتیجه performance کد فعلی نیست و آزمون TCP/تله‌متری ۵۰۰۰کنتوری روی VPS اجرا نشد. Worker پس از آزمون healthy ماند و کلید SSH موقت حذف شد.
- جریان‌های API الکترومغناطیسی در E2Eهای نقش‌محور و آزمون بار ایزوله اعتبارسنجی شدند. باقی‌ماندهٔ محصول: تعیین freshness و retention برای snapshot تنظیمات و تعیین هدف ظرفیت/SLO؛ نتیجهٔ بار فعلی اندازه‌گیری است و به‌تنهایی هدف پذیرش تعریف نمی‌کند. پس از ثبت این تصمیم‌ها می‌توان نسخهٔ V0.3 را با معیار پذیرش نهایی بست. اولتراسونیک و Gateway/DCU کامل خارج از محدودهٔ V0.3 می‌مانند.

## به‌روزرسانی ۱۴ نوامبر ۲۰۲۶ — مجوزهای جاری کاربر و اعتبارسنجی کامل API

- `GET /api/v1/auth/me` اکنون کد نقش و آرایهٔ مجوزهای مؤثر همان نقش را برمی‌گرداند؛ برای کاربران قدیمی که `RoleDefinition` ندارند، مجوزها از سیاست legacy محاسبه می‌شوند. این امکان می‌دهد فرانت منوهای شرطی را از دادهٔ نشست بسازد و برای role catalog مدیریتی به دسترسی SystemAdministrator وابسته نباشد.
- OpenAPI نسخه‌دار و compatibility هر دو پارامتر `X-Operating-Unit-Id` را کنار `X-Tenant-Code` مستند می‌کنند؛ مدل `CurrentUser.permissions` نیز در هر دو قرارداد ثبت شده است. ارجاع‌های پارامتر محلی در دو فایل resolve شدند و YAML هر دو parse شد.
- آزمون E2E تغییر مجوز نقش را در نشست زنده گسترش داد: ابتدا `data.read` از `/auth/me` دیده و دسترسی خواندن تأیید می‌شود؛ پس از خالی‌کردن permission نقش، درخواست بعدی `/auth/me` مجوز خالی می‌دهد و فهرست کنتورها 403 می‌شود.
- اجرای Compose کامل با volumeهای تازه و مختص همین اجرا در ۱۴ نوامبر: Protocol **۱۸۲/۱۸۲**، Infrastructure/PostgreSQL **۵۹/۵۹**، E2E **۱۱ موفق، ۱ آزمون بار اختیاری skip**؛ exit code صفر. اجرای نخست روی volume قدیمی به‌علت Tenant code تکراری در دیتابیس تست fail شد؛ volume قبلی حفظ شد و run دوم با prefix مستقل پاک موفق شد. volumeهای run تمیز نیز پس از توقف سرویس‌ها حفظ شده‌اند.
- commitهای مستندات/OpenAPI و API روی شاخهٔ محلی `feature/configurable-roles` ثبت شده‌اند؛ در زمان ثبت این یادداشت، تغییر `/auth/me` هنوز commit نشده بود و بعداً در `d5d36a0` ثبت شد. آخرین اصلاح دامنهٔ واحد فعال و زیرواحدها در `32c330d` است. Push به GitLab هنوز انجام نشده است چون Git در این محیط non-interactive credential نمی‌گیرد. هیچ استقرار تازه‌ای روی VPS انجام نشده؛ upgrade از schema عملیاتی قدیمی و runbook rollback نسخه همچنان اثبات‌نشده‌اند.
- وابستگی‌های باقی‌مانده: دریافت تصمیم ماتریس مجوزهای دقیق شش نقش، مرجع معتبر برای استان/شهر و Gateway/DCU (در صورت ورود به دامنه)، و مستندات/قابلیت پروتکل برای پروفایل‌های غیرالکترومغناطیسی. وضعیت rollout تست تا push/credential و تأیید مسیر migration/rollback باز است.

## به‌روزرسانی ۱۴ نوامبر ۲۰۲۶ — دامنهٔ واحد فعال و زیرواحدها

- انتخاب `X-Operating-Unit-Id` اکنون واحد انتخابی و زیرواحدهای مجاز آن را در فهرست‌ها و بررسی دسترسی اعمال می‌کند؛ زیرواحدهای خارج از انتساب کاربر همچنان حذف می‌شوند. ایجاد/انتساب کنتور و مشترک نیز از همین دامنه استفاده می‌کند.
- در ویرایش مشترک و ساخت اشتراک، حذف `OperatingUnitId` از درخواست باعث حفظ واحد موجود می‌شود؛ انتخاب واحد فعال به‌تنهایی دیگر انتساب رکورد را جابه‌جا نمی‌کند.
- آزمون E2E پوشش می‌دهد که کاربر با دسترسی به واحد فرزند، دادهٔ مشترکین و کنتورهای همان واحد و فرزند آن را ببیند و دادهٔ واحد هم‌سطح را نبیند؛ همچنین در ویرایش مشترک/ساخت اشتراک، حذف شناسهٔ واحد انتساب قبلی را حفظ می‌کند. اجرای Compose با volume مستقل `aria-mdm-childscope-20261114-1`: Protocol **۱۸۲/۱۸۲**، Infrastructure/PostgreSQL **۵۹/۵۹**، E2E **۱۱ موفق و ۱ آزمون بار اختیاری skip**؛ exit code صفر. containerها پس از اجرا متوقف شدند و volumeهای منحصربه‌فرد حفظ شدند. این تغییر هنوز روی VPS مستقر نشده است.

## به‌روزرسانی ۱۴ نوامبر ۲۰۲۶ — هم‌ترازی حداقل رمز کاربر با سند فرانت

- سند مرجع فرانت حداقل ۸ نویسه با حرف کوچک، حرف بزرگ، عدد و نماد را برای رمز جدید تعیین می‌کند. اعتبارسنجی backend ثبت‌نام، reset مدیریتی و تغییر رمز از ۱۲ به ۸ نویسه تغییر کرد؛ حداقل ۱۲ نویسهٔ رمز bootstrap عملیاتی دست‌نخورده ماند.
- هر دو قرارداد OpenAPI اکنون `minLength: 8` را برای رمز ثبت‌نام/reset/تغییر رمز اعلام می‌کنند. E2E رمز ۷ نویسه‌ای را رد و رمز دقیقاً ۸ نویسه‌ایِ دارای ترکیب الزامی را از جریان تغییر اجباری می‌پذیرد.
- اجرای Compose مستقل `aria-mdm-password8-20261114-1` موفق شد: Protocol **۱۸۲/۱۸۲**، Infrastructure/PostgreSQL **۵۹/۵۹**، E2E **۱۱ موفق و ۱ آزمون بار اختیاری skip**؛ exit code صفر. E2E رمز ۷ نویسه‌ای را رد کرد و رمز ۸ نویسه‌ای را در تغییر اجباری پذیرفت. اجرای تکراری `aria-mdm-password8-dash-20261114-1` نیز همین نتایج را داشت و آزمود که header واحد فعال dashboard را به واحد فرزند و دو کنتور مجازش محدود می‌کند. کانتینرها متوقف و volumeهای مختص اجرا حفظ شدند؛ روی VPS مستقر نشده است.

## به‌روزرسانی ۷ دسامبر ۲۰۲۶ — مالکیت آستانهٔ اتصال و اصلاح قرارداد

- آستانهٔ `recentWithinMinutes` اکنون فقط از تنظیم مشترک سرور `Dashboard:RecentlySeenWithinMinutes` خوانده می‌شود؛ کلاینت این مقدار را به داشبورد، فهرست/جزئیات کنتور یا خلاصهٔ مناطق نمی‌فرستد. مقدار مؤثر همچنان در پاسخ‌ها برمی‌گردد. تنظیم پیش‌فرض محلی ۴۵ دقیقه است.
- endpoint خلاصهٔ مناطق در نگاشت WebApi ثبت است و تست ثبت route آن را تأیید می‌کند. اگر VPS هنوز برای این مسیر 404 می‌دهد، این checkout خطا را بازتولید نمی‌کند و باید نسخهٔ مستقرشده بررسی شود؛ در این به‌روزرسانی هیچ استقرار VPS انجام نشد.
- `GET /api/v2/users/summary` فیلد `nonArchivedTotal` را اضافه می‌کند؛ `total` همچنان جمع هر چهار دسته و شامل آرشیوی‌هاست. رمز ثبت‌نام، reset و تغییر رمز به حداقل ۱۲ نویسه محدود است.
- فیلدها، فیلترها، مرتب‌سازی و endpoint شهرستان از API و OpenAPI حذف شدند. ستون‌های قدیمی شهرستان در دیتابیس برای سازگاری داخلی حفظ شده‌اند و از پاسخ‌های API خوانده یا نمایش داده نمی‌شوند.
- بررسی محلی: build WebApi و EndToEnd.Tests موفق؛ تست‌های WebApi **۷/۷** موفق؛ سه فایل OpenAPI بدون خطای YAML parse شدند و تست قرارداد بررسی کرد که route شهرستان و query آستانه وجود ندارد. خود E2E نیازمند اتصال به دیتابیس و Worker اختصاصی است و در این اجرا انجام نشد.
