# محیط آزمون محلی Docker

این Compose برای اجرای یک نمونهٔ جداگانه از WorkerService و آزمون‌های پروتکل و PostgreSQL روی همان میزبان است. هیچ تنظیم اتصال به VPS یا پایگاه‌دادهٔ عملیاتی در آن وجود ندارد.

## اجرا

برای اجرای کامل و ایزوله از ریشهٔ مخزن، از wrapper استفاده کنید:

```sh
./scripts/run-isolated-docker-test-suite.sh
```

این wrapper برای هر اجرا project name یکتا می‌سازد و `TEST_VOLUME_PREFIX` را هم به همان مقدار مجبور می‌کند؛ مقدار exportشدهٔ محیط یا `.env` نمی‌تواند اجرای wrapper را به volume پایدار وصل کند. در پایان فقط container/network/volumeهای همان اجرا را پاک می‌کند. volumeهای پایدار تست و volumeهای Compose دیگر دست‌نخورده می‌مانند.

برای اجرای دستی، `-p` یکتا بدهید. `docker-compose.test.yml` اکنون نام volume را از project می‌سازد؛ `TEST_VOLUME_PREFIX` هم در صورت نیاز override صریح است:

```sh
docker compose -p aria-mdm-clean -f docker-compose.test.yml up --build --abort-on-container-exit --exit-code-from test-runner
docker compose -p aria-mdm-clean -f docker-compose.test.yml down --volumes --remove-orphans
```

نام ثابت `aria-sanjesh-mdm-test` برای اجرای معمولی است که عمداً دادهٔ volumeهای ذخیره‌شده را دوباره استفاده می‌کند. اگر migration در آن DB خطای کد تکراری Tenant داد، آن volume را reset یا دستی تغییر ندهید؛ wrapper بالا از volumeهای تازه استفاده می‌کند.

## سرویس‌ها و پورت‌ها

برای آزمون دسترسی audit، WorkerService یک API key جداگانهٔ صرفاً آزمایشی با نقش `SystemAdministrator` دارد. API key معمولی همچنان `TenantReader` است؛ E2E رد دسترسی Reader و دسترسی Admin به فهرست صفحه‌بندی‌شدهٔ رخدادهای `ApiAudit` را بررسی می‌کند. کلید محیطی اختیاری استقرار `API_ADMIN_KEY` برای همین scope در صورت نیاز به audit API استفاده می‌شود و باید با کلیدی متفاوت از `API_KEY` تنظیم شود.

- `postgres-test`: PostgreSQL 17 با دیتابیس و گذرواژهٔ صرفاً آزمایشی؛ روی `127.0.0.1:55432` در دسترس است.
- `worker-test`: یک WorkerService جدا؛ API روی `127.0.0.1:25080` و TCP کنتور روی `127.0.0.1:25502` منتشر می‌شود.
- `test-runner`: پس از سالم‌شدن WorkerService، آزمون‌های Protocol، Infrastructure و API-to-TCP E2E را اجرا می‌کند و نتیجهٔ ناموفق را به Compose برمی‌گرداند.
- برای fault-test دیسک، `test-runner` یک `tmpfs` محدود ۱۶ MiB روی `/var/lib/water-meter/disk-full-test` دارد؛ آزمون فقط همان mount موقت را پر می‌کند و پرکننده در ۳۲ MiB سقف ایمنی دارد.

تمام گذرواژه‌ها، کلید AES و API key داخل Compose مقادیر ثابت آزمایشی هستند و نباید در محیط عملیاتی استفاده شوند. پورت‌ها فقط به loopback میزبان bind شده‌اند. login آزمون با نقش `TenantOperator` و API key با نقش `TenantReader`، هر دو برای `e2e-tenant` تنظیم شده‌اند؛ آزمون E2E این tenant و tenant جداگانهٔ fixture را در دیتابیس ایزوله می‌سازد.

برای اجرای simulator اختیاری، ابتدا WorkerService را با همین Compose بالا بیاورید و یک meter با شناسهٔ `000000000001` و یک فرمان read برای `70DA` در دیتابیس تست آماده کنید؛ سپس سرویس `terminal-simulator` را با profile `simulator` اجرا کنید. این سرویس فقط به WorkerService و PostgreSQL همین Compose متصل می‌شود.

پاکسازی داده با `Retention:Enabled` و دوره‌های مستقل `SystemEventLogDays`, `CommunicationLogDays`, `TelemetryRecordDays`, `RawRecordDays`, `DailyFrozenLogDays` و `AlarmStatusLogDays` تنظیم می‌شود. سیاست appsettings پایه به‌ترتیب ۹۰/۳۰/۳۶۵/۳۶۵/۳۶۵/۳۶۵ روز است؛ اجرای دوره‌ای هر ۲۴ ساعت و batch برابر ۱۰۰۰ ردیف است. صفر یک گروه را از پاکسازی خارج می‌کند و `Retention:Enabled=false` کل worker را خاموش می‌کند. worker پس از گذشت اولین فاصلهٔ اجرا پاکسازی می‌کند؛ آزمون integration، حذف batch را جداگانه فقط روی ردیف‌های مصنوعی همین Compose می‌سنجد.

آزمون E2E پیش از اتصال، connection string، آدرس/پورت API و TCP، کلید AES، credential و مسیر firmware را با allowlist آزمایشی تطبیق می‌دهد. مسیر نسخه‌دار `/api/v1` برای login و GET آزموده می‌شود؛ درخواست‌های بدون توکن به مسیرهای versioned و compatibility باید 401 بگیرند. API key نقش Reader برای GET=200 و ثبت فرمان/آپلود firmware/خواندن audit=403 بررسی می‌شود؛ API key مستقل SystemAdministrator فقط رخدادهای ApiAudit را با صفحه‌بندی محدود می‌خواند و پاسخ، exceptionDetails را شامل نمی‌شود. endpoint فرمان با idempotency مفقود باید 400 بدهد، ثبت معتبر 202 و استفادهٔ دوباره از کلید با محتوای متفاوت 409. login اپراتور، فرمان read، سکوت کنتور روی TCP باز به‌مدت ۳۰ ثانیه، retry دوم با محتوای فرمان و REQID یکسان و شمارهٔ فریم سرور افزایشی، پاسخ و tracking نهایی `Succeeded` را در همان اتصال بررسی می‌کند. policy چهار ارسال کل را تعریف می‌کند و E2E مسیر retry را تا attempt دوم می‌پوشاند. آپلود multipart با ورودی path traversal بررسی می‌شود؛ فایل باید زیر مسیر firmware بماند و در cleanup تست حذف شود. همچنین فهرست کنتورها را به tenant خودی محدود می‌کند و جزئیات/فهرست فرمان و ثبت فرمان برای کنتور tenant دیگر را با 404 می‌بندد. سناریوی E2E قطع وسط write، چهار حالت malformed frame را در برابر `TcpServer` واقعی بررسی می‌کند؛ attempt برابر `WriteFailedUnknown` می‌شود، `SentAt` فرمان ارسال‌نشده روی sentinel می‌ماند و فرمان `Pending` می‌ماند. آزمون PostgreSQL نیز recovery تلاش `Prepared` باقی‌مانده از process قبلی را به `WriteFailedUnknown` بررسی می‌کند. اجرای کامل Compose در ۱۵ اکتبر ۲۰۲۶ با موفقیت پایان یافت: Protocol **۱۷۳/۱۷۳**، Infrastructure/PostgreSQL **۳۴/۳۴**، E2E **۶ موفق، ۱ load اختیاری skip**؛ retry زمان‌بندی‌شده روی TCP و retention روی دادهٔ synthetic آزموده شدند. health checkها موفق شدند، سرویس‌های تست پس از runner متوقف شدند و volumeها حفظ شدند.

در تست tenant boundary، درخواست وضعیت firmware و آپلود multipart برای meter متعلق به tenant دیگر هر دو 404 می‌گیرند؛ تست آپلود با فایل/نسخهٔ معتبر انجام می‌شود تا ردشدن از scope پیش از ذخیره‌سازی firmware بررسی شود.

آخرین اجرای کامل Compose در ۱۵ اکتبر ۲۰۲۶ پس از اصلاح عمر قفل‌های handshake موفق بود: Protocol **۱۷۲/۱۷۲**، Infrastructure/PostgreSQL **۲۳/۲۳** و E2E **۶/۶**؛ آزمون بار اختیاری **۱ skip**. سناریوی هر دو spool پس از پرشدن tmpfs، E2E قاب ناقص و firmware tenant بیگانه نیز در این suite پوشش دارند. آخرین بار آزمایشی جداگانه با ۵۰۰۰ کنتور، ۳۹٬۸۰۰ گزارش و timeout test runner برابر ۶۰۰s موفق شد؛ cadence هدف ۱۲۰s در عمل ۲۶۸٫۴s بود. profile و peak منابع در `operations-readiness-fa.md` آمده‌اند.

## آزمون بار ۵۰۰۰ کنتور

آزمون بار فقط با Compose و volumeهای مستقل اجرا می‌شود؛ Compose نام سرویس، پروژه، شبکه و volumeهای `aria-sanjesh-mdm-load-*` و پورت‌های loopback جدا دارد. اتصال database و AES test-only را در کد آزمون allowlist می‌کند. برای اجرا:

```sh
./scripts/run-docker-load-test.sh
```

این wrapper برای هر بار اجرا project و volume prefix یکتا می‌سازد و فقط منابع همان اجرای load را پیش و پس از آزمون پاک می‌کند تا اجرای قبلی، spool و tenantهای stale را منتقل نکند یا volumeهای اجرای دیگر را حذف نکند. volumeهای Compose عادی و هر سرویس دیگر خارج از پروژهٔ load دست‌نخورده می‌مانند. فایل overlay برای جایگزینی فهرست پورت‌ها از `!override` استفاده می‌کند و به Docker Compose نسخهٔ ۲٫۲۴٫۴ یا جدیدتر نیاز دارد.

runner، به‌صورت پیش‌فرض ۵۰۰۰ کنتور مصنوعی ثبت می‌کند؛ برای سنجش سناریوی کوچک‌تر `TEST_METER_LOAD_METER_COUNT` از ۱۰۰۰ تا ۵۰۰۰ قابل تنظیم است. duration، اندازهٔ سه cohort و concurrency handshake/report نیز از طریق متغیرهای `TEST_METER_LOAD_*` قابل تنظیم‌اند. duration ترکیبی در بازهٔ ۲۰ تا ۱۸۰ ثانیه است. timeout کلی اجرا با `TEST_METER_LOAD_TIMEOUT_SECONDS` قابل‌تنظیم است (پیش‌فرض ۳۰۰، بازهٔ ۶۰ تا ۹۰۰ ثانیه) و باید از mixed-rate duration بیشتر باشد؛ این timeout ارسال simulator و انتظار drain را نیز محدود می‌کند. concurrency handshake در بازهٔ ۱ تا ۱۰۰ و report در بازهٔ ۱ تا ۱۰۰۰ پذیرفته می‌شود؛ cadence باید duration را تقسیم کند و هر اجرا حداکثر ۱۰۰۰۰۰ گزارش دارد. report concurrency بالاتر از ۱۰۰۰ پیش از شروع بار توسط guard آزمایشی رد می‌شود و حد سرور نیست. سقف pool Worker در overlay با `TEST_WORKER_DB_MAX_POOL_SIZE` تنظیم می‌شود (پیش‌فرض ۱۰۰) و sample متریک‌های Worker هر ۲۵۰ms با token test-only از `/metrics` گرفته می‌شود. profile پیش‌فرض ۴۰ handshake و ۲۵۰ report هم‌زمان با cohortهای ۱۰۰۰/۱۵۰۰/۲۵۰۰ و cadence هدف ۵/۱۰/۲۰ ثانیه است.

یک اجرای غیرپیش‌فرض برای راستی‌آزمایی تنظیمات، cohortهای ۵۰۰/۱۰۰۰/۳۵۰۰ با cadence ۱۰/۲۰/۲۰ ثانیه و concurrency برابر ۶۰ handshake و ۳۰۰ report را به‌کار برد؛ **۱۰۵۰۰ report** بدون خطا ثبت شد و schedule **۵۲٫۶s** طول کشید. این profile بار کمتری از baseline دارد و برای مقایسهٔ ظرفیت استفاده نمی‌شود. نمونه‌برداری قبلی یک‌ثانیه‌ای با profile پیش‌فرض peak CPU runner/Worker/PostgreSQL را **۲۸۷٫۷۹٪/۲۳۸٫۱۱٪/۱۵۲٫۵۰٪** و peak RAM را **۵۳۴٫۳/۲۳۵٫۸/۱۷۷٫۷MiB** ثبت کرده بود. cadence baseline محقق نشد؛ اجرای طولانی، مرحله‌بندی بار، CPU/RAM هم‌زمان، نقطهٔ خطا و fault زیر بار هنوز باز است.

دو اجرای هم‌بار با همان cohortها برای بررسی concurrency انجام شد: concurrency handshake/report برابر **۱۰۰/۲۵۰**، schedule **۷۱٫۰s**، report cycle p95 **۱۶۴۶٫۳ms**، persist **۸۶٫۱/s**، peak اتصال DB **۹۶/۳۰۰** و spool **۹۶۰۱**؛ نسبت به baseline، بهبود schedule ناچیز بود. با concurrency **۱۰۰/۴۰۰**، schedule **۶۸٫۶s** شد ولی report cycle p95 به **۲۳۱۰٫۷ms** رسید، persist به **۸۳٫۸/s** افت کرد و peak اتصال DB به **۱۰۲/۳۰۰** و spool به **۱۰۶۸۶** افزایش یافت. هر دو اجرا بدون خطا بودند؛ افزایش هم‌زمانی به‌تنهایی هدف ۲۰ثانیه‌ای را محقق نمی‌کند و تنظیم ۴۰۰ report فشار بیشتری ایجاد کرد.
در profile report concurrency=۵۰۰، scrape متریک نشان داد pool پیش‌فرض ۱۰۰ به peak **۹۹ used از ۱۰۰** رسید؛ ۱۴۵۰۰ گزارش بدون خطا، schedule **۷۰٫۴s**، cycle p95 **۳۰۸۰٫۹ms**، persist **۱۲۸٫۴/s**، drain **۷٫۴۴s** و peak کل DB **۱۰۲/۳۰۰** بود. اجرای هم‌بار جدا با سقف test-only **۲۰۰** به **۱۰۱/۲۰۰ used**، schedule **۷۱٫۴s**، cycle p95 **۲۹۸۹٫۸ms**، persist **۱۳۰٫۱/s**، drain **۶٫۰۷s** و peak DB **۱۰۴/۳۰۰** رسید. این دو run منفرد افزایش سقف production را ثابت نمی‌کنند؛ برای نتیجهٔ پایدار، تکرار آزمون و اندازه‌گیری CPU/RAM هم‌زمان لازم است.

در اجرای ۱۵ اکتبر ۲۰۲۶ با stream پیوستهٔ Docker stats و concurrency handshake/report برابر ۱۰۰/۵۰۰، ۵۰۰۰ کنتور و ۱۴۵۰۰ گزارش بدون خطا پردازش شدند: schedule **۷۲٫۵s**، report cycle p95 **۳۷۰۷٫۲ms**، persist **۱۲۸٫۱/s**، drain **۶٫۲۱s**، pool Worker **۱۰۰/۱۰۰**، peak DB **۱۰۲/۳۰۰** و spool **۴۵۹۱**. نمونه‌بردار ثبت کرد: runner CPU/RAM peak **۹۹٫۵۱٪/۹۵٫۶ MiB**، Worker **۹۴٫۲۶٪/۹۳٫۷ MiB** و PostgreSQL **۹۹٫۱۷٪/۷۲٫۵ MiB**؛ تعداد نمونه برای هر کانتینر **۲۸۷** بود. این یک run است و برای SLO یا ظرفیت production کافی نیست.

اجرای report concurrency=۱۰۰۰ در ۱۵ اکتبر ۲۰۲۶: ۵۰۰۰ نشست هم‌زمان و ۱۴۵۰۰ گزارش با خطای صفر؛ handshake اولیه **۳۰۵٫۲/s** (p50 **۱۰۸٫۱ms**، p95 **۲۵۱٫۸ms**)، reconnect **۹۵۰۰** با نرخ **۱۳۵٫۰/s** (p50 **۶۷٫۰ms**، p95 **۹۹٫۳ms**)، ارسال **۱۳۴٫۴/s**، چرخهٔ report p50 **۵۰۶۴٫۶ms** و p95 **۵۵۱۷٫۴ms**، persist **۱۲۲٫۴/s**، ingest p50 **۴۴۷٫۸ms** و p95 **۹۲۳٫۵ms**، drain **۱۰٫۶۲s**، peak اتصال DB **۴۴/۳۰۰**، pool Worker **۴۲/۱۰۰** و peak spool **۵۵۰۰**. schedule هدف ۲۰ثانیه‌ای در عمل **۷۰٫۴s** شد. این اجرای منفرد، عبور سالم از بار ۱۰۰۰ را نشان می‌دهد، ولی هدف cadence یا ظرفیت پایدار production را تأیید نمی‌کند.

در اجرای رسمی مجدد در ۱۴ نوامبر ۲۰۲۶ با profile پیش‌فرض ۴۰ handshake و ۲۵۰ report هم‌زمان، **۵۰۰۰** اتصال و **۱۴۵۰۰** گزارش بدون خطا پردازش شدند: mixed-rate هدف **۲۰s** در عمل **۷۷٫۲s** شد، reports persisted **۱۱۹٫۱/s**، drain **۷٫۶۳s**، cycle p95 **۱۷۴۰٫۵ms**، peak DB **۴۴/۳۰۰**، pool Worker **۴۲/۱۰۰** و peak spool **۴۰۹۴** بود. Docker stats با ۳۲۹ نمونه CPU peak runner/Worker/PostgreSQL را **۹۷٫۷۸٪/۹۷٫۲۹٪/۹۹٫۶۹٪** و RAM peak را **۶۴۸٫۱/۹۳٫۷/۶۷٫۹ MiB** ثبت کرد. آزمون موفق و پاکسازی volumeهای یکتای همان run نیز در log تأیید شد؛ این یک run محلی است و SLO یا ظرفیت production را اثبات نمی‌کند.

در تکرارهای رسمی ۱۴ نوامبر برای بررسی concurrency، هیچ profile بار هدف ۲۰ثانیه‌ای را محقق نکرد. با handshake/report برابر **۴۰/۵۰۰**، ۱۴۵۰۰ گزارش بدون خطا، schedule **۷۷٫۹s**، persist **۱۱۹٫۳/s** و cycle p95 **۳۲۴۹٫۶ms** ثبت شد؛ در baseline **۴۰/۲۵۰** این اعداد **۷۷٫۲s**، **۱۱۹٫۱/s** و **۱۷۴۰٫۵ms** بودند. بنابراین افزایش report concurrency throughput معناداری نداد و latency را بدتر کرد. اجرای **۶۰/۵۰۰** نیز schedule **۷۷٫۸s**، cycle p95 **۳۶۲۲٫۴ms**، DB **۶۴/۳۰۰** و pool Worker **۶۲/۱۰۰** داشت؛ اجرای **۱۰۰/۵۰۰** schedule **۸۰٫۲s**، cycle p95 **۳۸۱۹ms** و pool Worker **۹۹/۱۰۰** داشت. خطای پروتکل در هر سه اجرا صفر بود.

نمونه‌برداری Docker stats در profileهای ۴۰/۵۰۰، ۶۰/۵۰۰ و ۱۰۰/۵۰۰ CPU runner/Worker/PostgreSQL را به‌ترتیب **۹۴٫۵/۹۸٫۶/۹۹٫۹٪**، **۹۴٫۵/۹۶٫۲/۹۹٫۴٪** و **۹۹٫۹/۹۷٫۷/۹۹٫۳٪** ثبت کرد. همه یک اجرای منفرد روی همین میزبان‌اند؛ این داده‌ها اشباع CPU در setup آزمایشی را نشان می‌دهند، اما bottleneck پایدار یا ظرفیت production را به تنهایی تعیین نمی‌کنند. profile پیش‌فرض **۴۰/۲۵۰** از نظر p95 بهتر باقی ماند.

آزمون fault-under-load در ۱۵ اکتبر ۲۰۲۶: پس از ثبت **۱۴۱۰۰** گزارش، کانتینر PostgreSQL به‌مدت **۱۰ ثانیه** pause و سپس unpause شد؛ Compose اجرا را abort نکرد. load runner با concurrency handshake/report برابر ۱۰۰/۵۰۰ در پایان **۱۴۵۰۰/۱۴۵۰۰** گزارش را تأیید کرد، خطای پروتکل **۰** بود، drain **۱۷٫۶۹s** شد، peak spool **۵۲۰۰**، peak اتصال DB **۱۰۳/۳۰۰** و pool Worker **۱۰۰/۱۰۰** بود. این سناریو بازیابی کوتاه زیر بار را نشان می‌دهد؛ outage طولانی، fault وسط reconnect و نقطهٔ اشباع را اثبات نمی‌کند.

اجرای کامل Compose در ۲۰ نوامبر ۲۰۲۶ با موفقیت پایان یافت: Protocol **۱۸۲/۱۸۲**، Infrastructure **۵۹/۵۹** و E2E **۱۴ پاس، ۱ آزمون بار skip**. این checkout شامل آزمون‌های API فیلترهای چندانتخابی جدید نیز بود. محیط ایزوله پس از اجرا متوقف شد و volumeهای یکتای همان run حذف شدند؛ این نتیجه backend را بررسی می‌کند و evidence کنتور واقعی/VPS نیست.

دو اجرای بار تازه در ۲۰ نوامبر ۲۰۲۶: سناریوی **۱۰۰۰** کنتور با profile پیش‌فرض ۲۰ثانیه‌ای، **۱۰۰۰ اتصال هم‌زمان و ۵۰۰۰ گزارش** را بدون خطا ثبت کرد، اما mixed-rate در عمل **۸۰٫۸s** شد؛ نرخ persist **۴۵٫۲ report/s**، cycle p95 **۴۷۴۷ms** و ingest p95 **۹۶۶ms** بود. CPU peak runner/Worker/PostgreSQL **۹۶٫۶۵٪/۹۷٫۹۵٪/۹٫۹۸٪** و RAM peak **۹۴٫۴/۲۰۴٫۹/۹۵٫۸ MiB** ثبت شد. سناریوی پیش‌فرض **۵۰۰۰** کنتور در همان میزبان، هنگام ارسال گزارش‌های دوره‌ای به timeout harness برابر **۳۰۰s** رسید؛ LOAD_RESULT کامل نشد و CPU peak **۹۶٫۰۵٪/۹۹٫۹۶٪/۹٫۳۴٪** بود. این اجراها ۱۰۰۰ اتصال هم‌زمان با profile پیش‌فرض و ۵۰۰۰ اتصال در profile کم‌تکرار را نشان می‌دهند، اما cadence پنج‌ثانیه‌ای یا SLO را تأیید نمی‌کنند؛ profile پیش‌فرض ۵۰۰۰ کنتور timeout شد و cadence واقعی تجهیزات باید مبنای آزمون بعدی باشد.

profile تکمیلی **۵۰۰۰** کنتور با یک چرخهٔ تکراری در هر **۲۰s** نیز در ۲۰ نوامبر اجرا شد: **۵۰۰۰ اتصال هم‌زمان، ۱۰٬۰۰۰ گزارش و صفر خطا**؛ اما بازهٔ ۲۰ثانیه‌ای هدف در عمل **۱۰۸s** شد، نرخ persist **۴۷٫۱ report/s**، cycle p95 **۴۴۷۸ms** و ingest p95 **۹۵۰ms** بود. CPU peak runner/Worker/PostgreSQL **۹۷٫۶۸٪/۹۹٫۵۳٪/۹۵٫۳۵٪** و RAM peak **۹۴٫۸/۳۳۸٫۵/۹۹٫۸ MiB** ثبت شد. این اجرا برقرارشدن ۵۰۰۰ اتصال و پایداری دو موج گزارش را تأیید می‌کند، ولی cadence ۲۰ثانیه‌ای یا SLO تولید را ثابت نمی‌کند؛ profile پیش‌فرض ۵۰۰۰ کنتور همچنان timeout شد.
