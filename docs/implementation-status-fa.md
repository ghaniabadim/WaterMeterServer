# وضعیت اجرای نقشه‌راه

آخرین بررسی: ۱۴۰۵/۰۷/۲۳ (۱۵ اکتبر ۲۰۲۶)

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

- آخرین اجرای کامل Compose تست در ۱۵ اکتبر ۲۰۲۶، پس از افزودن job و migration retention، با Protocol **۱۵۸/۱۵۸**، Infrastructure/PostgreSQL **۱۸/۱۸** و E2E **۵/۵** موفق بود؛ load اختیاری **۱ skip** ماند. کانتینرهای Worker و PostgreSQL فقط در Compose تست اجرا شدند و در پایان متوقف شدند؛ volumeهای تست حفظ شدند.
- `dotnet build WaterMeterServer.WorkerService/WorkerService.csproj --no-restore -m:1 -nodeReuse:false`: آخرین اجرای محلی موفق، ۰ هشدار و ۰ خطا.
- `dotnet test WaterMeterServer.Protocol.Tests/WaterMeterServer.Protocol.Tests.csproj --no-restore -m:1 -nodeReuse:false`: آخرین اجرای Docker محلی ۱۲۵ تست موفق و بدون شکست.
- `dotnet test WaterMeterServer.Infrastructure.Tests/WaterMeterServer.Infrastructure.Tests.csproj --no-restore -m:1 -nodeReuse:false`: آخرین اجرای Docker محلی روی PostgreSQL 17، ۱۳ تست موفق و بدون شکست.
- `dotnet build WaterMeterServer.slnx --no-restore` در Linux با وجود پروژهٔ `net10.0-windows` موفق شد: **۰ هشدار و ۰ خطا**، شامل build شدن `WaterMeterServer.FotaClient`. property شرطی `EnableWindowsTargeting` در پروژه فعال است؛ این فقط cross-build را ممکن می‌کند و اجرای برنامه همچنان به Windows نیاز دارد.
- سرویس PostgreSQL 17 در Compose تست پس از اجرای آزمون‌ها متوقف شد؛ volume تست حفظ شده است.
- `git diff --check`: موفق.

## مرحلهٔ استخراج قرارداد پروتکل

- ماتریس اولیه در `docs/protocol-contract-matrix-fa.md` ثبت شد: قالب فریم و handshake، AES/CRC، offsetهای `70F2H`، اشیای گزارش/رکورد و موارد FOTA، با پیوند به صفحه/جدول مرجع و تست‌های موجود.
- تعارض‌های مهم مستند شد: payload `70F2H` برابر ۵۰ در Word در برابر ۴۹ در Excel/vector؛ فیلد remaining برابر ۵ در Word در برابر زیرشناسهٔ ۴‌بایتی Excel؛ طول چاپ‌شدهٔ `B06BH` در برابر جمع اجزای ۲۵‌بایتی؛ مجوزهای `0067H`, `70F4H`, `70F5H`؛ و پاسخ ID ناشناخته در read/write/record.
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
- آزمون socket `TcpServer_HandlesFragmentedHandshakeAndCoalescedRetryOnSameConnection`، handshake را در دو قطعه می‌فرستد و باقی‌مانده به‌همراه تکرار handshake را در یک write ترکیب می‌کند؛ دو پاسخ با SID یکسان و socket باز بررسی می‌شوند. این تغییر روی Compose test-only با Protocol ۱۳۰/۱۳۰، Infrastructure ۱۳/۱۳ و E2E ۲/۲ موفق اعتبارسنجی شد؛ load تست عمداً skip ماند.
- `FrameParser` اکنون به‌طور آزمون‌شده type، version و Control Domain بیرونی نامعتبر را رد می‌کند.
- `FrameDispatcher` فقط گزارش `ControlReporting=01` را از کنتور پردازش می‌کند؛ مقادیر server-to-terminal یعنی `02` و `05` رد می‌شوند و MID/frame number ورودی یا state مصرف نمی‌شود. `FrameDispatcher_RejectsServerToTerminalControlCodesFromMeter` این مرز را می‌آزماید؛ fixture دوام فریم نیز به Control ورودی درست اصلاح شد.
- نتیجهٔ تاریخی آن نوبت ۴۱ تست بود؛ راستی‌آزمایی تجمیعی جدید در انتهای مرحلهٔ سه آمده است. پروژهٔ تست NodaTime را با نسخهٔ 3.3.3 هم‌تراز کرده است. هشدار nullable موجود CS8618 برای `ConnectionContext.Device` در compile کامل قبلی دیده شد.
- صف فرمان‌های record (`07H`/`08H`) اکنون در هر پاسخ فقط یک فرمان برمی‌گزیند تا پاسخ رکورد به چند فرمان هم‌شماره نسبت داده نشود؛ سایر function codeها همچنان می‌توانند دسته‌ای ارسال شوند.
- پاسخ فرمان اکنون باید با Function Code درخواست متناظر باشد؛ پاسخ‌های مثبت 84/85/87/88 و پاسخ‌های منفی رکورد C7/C8 فقط برای درخواست متناظر پذیرفته می‌شوند. Function Code نامرتبط پیش از ثبت پاسخ یا تغییر وضعیت فرمان نادیده گرفته می‌شود و نگاشت آن تست واحد دارد.
- `CommandRetryPolicy` چهار تلاش کل و فاصلهٔ حداقل ۳۰ ثانیه را تعریف می‌کند. فرمان‌های خواندن 04/07/08 در اولین گزارش کنتور پس از سپری‌شدن فاصله دوباره ارسال می‌شوند؛ نوشتن‌ها خودکار تکرار نمی‌شوند و timeout آن‌ها نتیجهٔ نامعلوم را ثبت می‌کند. `AttemptCount` در `DeviceCommandLog` ذخیره و از endpointهای وضعیت برگردانده می‌شود. فرمان صف‌شده‌ای که تا ۱۰ دقیقه ارسال نشود با `QueueExpired` نهایی می‌شود. retry به گزارش بعدی کنتور وابسته است؛ ارسال زمان‌بندی‌شدهٔ مستقل روی TCP هنوز وجود ندارد.
- `DeviceCommandLog.Revision` به‌عنوان concurrency token افزایشی محافظت می‌کند؛ `WaterMeterDbContext.SaveChanges` آن را زیاد می‌کند تا timeout و پاسخ رقیب نتوانند تغییر یکدیگر را بی‌صدا بازنویسی کنند. آزمون دو DbContext روی PostgreSQL تأیید می‌کند writer قدیمی `DbUpdateConcurrencyException` می‌گیرد.
- مرحلهٔ parser هنوز کامل نیست: بردار مستقل read/write و همهٔ پاسخ‌های منفی، framing directions، unknown Data ID و continuation رکوردها باید بررسی شوند.

## مرحلهٔ سه — نشست‌ها و اتصال TCP (پیشرفت جزئی)

- مسیر transport اکنون علاوه بر تطبیق SID با context اتصال، SID را در `ISessionManager` نیز اعتبارسنجی می‌کند؛ در نتیجه context قدیمی بعد از جایگزینی نشست مجاز به پردازش فریم نیست.
- mutation ساخت/حذف SID در `SessionManager` اتمیک شده است. قفل فعلی سراسری است و فقط روی عملیات mutation استفاده می‌شود؛ برای تعداد بالای handshake، قفل per-meter می‌تواند جایگزین شود.
- بنا به خواستهٔ کاربر، `SessionManager` (که در DI از قبل Singleton است) اکنون قفل async اختصاصی هر serial دارد؛ کل مسیر handshake همان meter، شامل بازیابی دستگاه و ثبت SID جدید، زیر همین قفل اجرا می‌شود و handshakeهای meterهای مختلف مستقل می‌مانند. semaphoreها در طول عمر singleton نگه داشته می‌شوند تا حذف زودهنگام قفل باعث ایجاد قفل‌های موازی برای یک serial نشود.
- ثبت اتصال فعال کنار SID در Singleton انجام می‌شود؛ ساخت SID جدید توکن اتصال قبلی همان serial را لغو می‌کند. پاک‌سازی اتصال قدیمی فقط وقتی نشست همان SID هنوز فعال است آن را حذف می‌کند.
- `TcpServer` اکنون taskهای اتصال را track می‌کند، cancellation مربوط به shutdown/جایگزینی نشست را به PipeReader/PipeWriter منتقل می‌کند، pipeها را کامل می‌کند و هنگام توقف listener تا بسته‌شدن taskهای ثبت‌شده صبر می‌کند.
- سقف اتصال و idle timeout قابل تنظیم اضافه شد؛ پیش‌فرض `TcpServer:MaxConnections=1000` و `TcpServer:IdleTimeoutSeconds=300` است. وقتی ظرفیت پر شود socket جدید پیش از ساخت task رد می‌شود؛ idle timeout در هر انتظار خواندن اعمال می‌شود. تنظیم‌ها در appsettings و هر دو Compose از env پشتیبانی می‌کنند.
- حداکثر طول فریم parser از `Protocol:MaxFrameLengthBytes` خوانده می‌شود (پیش‌فرض ۴۰۹۶، بازهٔ تنظیم ۲۵۶ تا ۶۵۵۳۵) و طول بالاتر از سقف پیش از دریافت payload رد می‌شود. اندازهٔ هر قطعهٔ خواندن با `TcpServer:ReadBufferBytes` (پیش‌فرض ۴۰۹۶) و سقف بافر Pipe ورودی با `TcpServer:MaxBufferedBytes` (پیش‌فرض ۶۵۵۳۶، حداکثر ۸ MiB) تنظیم می‌شود. سقف باید حداقل برابر بیشینهٔ فریم به‌علاوهٔ یک قطعهٔ خواندن باشد. Pipe با pause/resume threshold صریح کار می‌کند و یک consumer ترتیبی backpressure را تا socket منتقل می‌کند.
- `ConnectionContext.ResetForNewSession` شمارندهٔ درخواست، شمارهٔ فریم سرور، duplicate marker و پاسخ cache‌شده را در نشست تازه پاک می‌کند.
- آزمون‌های unit قفل per-meter، هم‌زمانی SID و reset نشست را پوشش می‌دهند. آزمون‌های dispatcher نیز فریم SID قدیمی، replay پاسخ duplicate در همان نشست و رد MID/frame number عقب‌رفته یا جهشی را بررسی می‌کنند. تصمیم کاربر برای MID این است که فقط MID دقیقاً بعدی پذیرفته شود؛ کد و آزمون‌ها همین سیاست را اعمال می‌کنند.
- handshake تکراری روی همان اتصال اکنون SID معتبر همان connection را دوباره پاسخ می‌دهد و نشست/سوکت خودش را جایگزین نمی‌کند. تست مستقلی برای این رفتار افزوده شد.
- آزمون مستقیم dispatcher نشان می‌دهد فریم transport با SID نشست جایگزین‌شده پاسخ پایان با termination=`01` می‌گیرد؛ آزمون socket قطع TCP وسط فریم نیز graceful shutdown را تأیید می‌کند.
- ارجاع تکراری `Microsoft.Extensions.Hosting` از `WorkerService.csproj` حذف شد؛ پس از restore تازه، build بدون هشدار موفق شد.
- پس از تغییر retry و concurrency، **۸۸/۸۸ تست پروتکل و ۳/۳ integration سبز**؛ build WorkerService موفق و بدون هشدار.
- آزمون socket برای رد پیکربندی بافری که حتی یک فریم حداکثری را جا نمی‌دهد اضافه شد. آزمون‌های socket واقعی سقف اتصال، idle timeout، shutdown، handshake معتبر/ردشده، جایگزینی، هم‌زمانی/تکرار و قطع وسط فریم را می‌پوشانند. مرحلهٔ سه نزدیک معیار خروج است، اما رفتار pause/resume زیر بار پرتراکم هنوز اندازه‌گیری نشده؛ قفل‌های per-meter تا عمر singleton در حافظه می‌مانند.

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
- retry فرمان read با حداکثر چهار تلاش تعریف شده، اما تلاش مجدد به فریم ورودی بعدی وابسته است. زمان‌بندی ارسال روی اتصال ساکت می‌تواند معنای تعامل پروتکل را تغییر دهد و تا تصمیم کاربر باز می‌ماند؛ retry خودکار write نیز به علت نتیجهٔ مبهم انجام نمی‌شود.
- ممیزی عملیات حساس، tenant boundary و محدودیت خواندن رخدادهای audit به SystemAdministrator پیاده‌سازی و آزموده شده‌اند؛ پوشش تغییرات مدیریتی هنوز باز است. پاکسازی retention پیاده‌سازی و فقط روی دادهٔ synthetic آزموده شده، اما انتخاب دورهٔ نگهداری از سوی مالک داده باز است.
- شبیه‌ساز و E2Eهای مسیرهای اصلی وجود دارند؛ fixtureهای مستقل برگرفته از بردار رسمی، طیف خطاهای عمومی شبکه/پروتکل و سناریوهای گستردهٔ read/write/record هنوز ناقص‌اند.
- آزمون بار ۵۰۰۰ اتصال موفق شد، اما cadence هدف ۲۰ ثانیه رعایت نشد. اجرای طولانی و fault زیر بار، peak منابع/connection pool به‌صورت زمان‌مند، metrics exporter/alerts و ظرفیت توافق‌شده هنوز اثبات نشده‌اند.
- backup/restore پایگاه محلی به‌شکل آزمایشی round-trip شده؛ backup هماهنگ firmware/spool، runbook rollback نسخه و retention فعال با دوره‌های مصوب برای تحویل عملیاتی آماده نیستند. health/readiness واقعی با DB تست بررسی شده است.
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
- `DataRetentionWorker` و پاکسازی دسته‌ای قابل‌تنظیم اضافه شدند: رخداد سیستم، لاگ ارتباط، تله‌متری خام، رکوردهای خام، log فریز روزانه و log آلارم/رخداد. سن هر گروه، فاصلهٔ اجرا و اندازهٔ batch از `Retention:*` می‌آید؛ صفر هر گروه را غیرفعال می‌کند و تنظیم پیش‌فرض کل worker خاموش است. پاکسازی communication log ثابت ۳۰روزه از worker آن برداشته شد تا حذف داده بدون سیاست تأییدشده فعال نشود. آزمون PostgreSQL با دادهٔ مصنوعی، batch=1، حذف فقط دادهٔ قدیمی و حفظ ردیف تازه را می‌سنجد؛ خاموش‌بودن پیش‌فرض و `Database.HasPendingModelChanges()==false` را نیز بررسی می‌کند. چون مدت نگهداری را مالک داده هنوز تعیین نکرده، مقادیر فعال در appsettings صفر/خاموش مانده‌اند و سیاست retention این معیار هنوز نیازمند تصمیم است.
- migration `20261015090000_AddRetentionIndexes` برای اجرای پاکسازی روی زمان دریافت `water_usage_records` و `daily_frozen_logs` index اضافه کرد؛ مدل EF و snapshot هم به‌روز شدند.
- پیش از فعال‌سازی migration در startup، `DatabaseMigrationSafety` وجود جدول‌های برنامه بدون marker migration اولیهٔ فعلی را تشخیص می‌دهد و fail-fast می‌کند. آزمون روی schema خالی اجازهٔ ادامه و روی schema legacy بدون marker رد صریح را تأیید می‌کند؛ این guard مسیر ارتقای schema legacy نیست.
- integration test هر بار دو schema جدا می‌سازد: migration کامل EF از schema خالی با بررسی marker/تعداد جدول‌ها و schema قدیمی synthetic که guard باید پیش از migration رد کند. هر دو schema پس از آزمون حذف می‌شوند؛ volume عمومی تست تغییر نمی‌کند.
- معیار ارتقای schema موجود هنوز کامل نیست: ساختار live قبلی به‌صورت محلی/آفلاین قابل تأیید کامل نبود و migration initial را نباید کورکورانه روی DB دارای جدول اجرا کرد. آزمون محلی Docker اکنون runner دارد؛ تطبیق schema عملیاتی همچنان نیازمند snapshot/بازبینی مستقل و خارج از این اجرای محلی است.

## بازبینی انتقال وضعیت پاسخ فرمان

- `ProcessCommandResponseObject` موفقیت ذخیره را به state machine برمی‌گرداند. پاسخ ناقص، نامرتبط یا خطای ذخیره باعث خروج از `SendingCommand` نمی‌شود؛ افزایش SequenceNumber پس از موفقیت SaveChanges انجام می‌شود.
- آزمون رگرسیون `FrameDispatcher_TruncatedCommandResponseKeepsWaitingForResponse` از مسیر عمومی DispatchAsync تأیید می‌کند پاسخ کوتاه حالت انتظار، sequence و شمارهٔ فریم سرور را تغییر نمی‌دهد. اجرای تازهٔ مجموعهٔ پروتکل: ۸۹/۸۹ موفق؛ diff check موفق.
- چهار ارسال زمان‌بندی‌شده روی اتصال ساکت هنوز پیاده/آزمون نشده است؛ CanRetry و انتخاب مجدد ردیف در گزارش بعدی به‌تنهایی معیار retry نقشه‌راه را برآورده نمی‌کنند. شمارش attempt و ثبت مستقل هر تلاش پیش از socket write پیاده شده و E2E زیر قطع جزئی socket، نتیجهٔ `WriteFailedUnknown` را بررسی می‌کند.

## پیشرفت ذخیرهٔ تله‌متری

- `TelemetryBatchProcessor` دیگر batch را پس از سه خطای DB کنار نمی‌گذارد؛ همان batch تا موفقیت نگه داشته و با backoff حداکثر ۳۰ ثانیه retry می‌شود. مکث پنج‌ثانیه‌ای پس از batch موفق حذف شد.
- درج خام و تجمیع داخل تراکنش صریح انجام می‌شوند. اولویت تشخیص تکرار شناسهٔ پایدار `ReportId` است؛ `(DeviceId, RecordedAt)` فقط برای رکوردهای قدیمی فاقد شناسه، fallback است. رکورد جدید فقط یک‌بار به aggregation می‌رسد.

- `ReplayingCommittedTelemetryBatchDoesNotIncreaseAggregates` روی PostgreSQL با همان ReportId ولی RecordedAt متفاوت در replay اجرا می‌شود و تعداد خام و SampleCount هر سه تجمیع را بررسی می‌کند. اجرای آخر این نوبت: integration ۵/۵ موفق؛ build WorkerService بدون هشدار و خطا؛ diff check موفق.
## صف بادوام تله‌متری و گزارش‌ها — در حال تکمیل

- `DurableTelemetryBuffer` به DI سرویس متصل شد. هر رکورد ابتدا در فایل موقت نوشته و Flush(true) می‌شود، سپس با rename به فایل JSON آماده منتقل می‌شود؛ در Linux پوشهٔ spool نیز پس از rename و acknowledgement با `fsync` همگام می‌شود تا تغییرات نام فایل ثبت شوند. Pop فقط خواندن است و حذف با Acknowledge پس از commit انجام می‌شود. مسیر با `Telemetry:SpoolPath` و سقف با `Telemetry:MaxSpoolBytes` تنظیم می‌شود (پیش‌فرض ۲۵۶ MiB). همگام‌سازی پوشه در پیاده‌سازی فعلی برای سیستم‌عامل‌های غیر Linux انجام نمی‌شود.
- index مشترک spool در startup از فایل‌های موجود بازسازی می‌شود؛ ظرفیت/bytes و gaugeهای count/bytes/oldest از همان نمای حافظه‌ای می‌آیند و انتخاب batch قدیمی‌تر از ساختار مرتب استفاده می‌کند، نه پیمایش و sort کل پوشه در هر بار Pop. آزمون restart، ترتیب oldest-first و آزادشدن ظرفیت پس از acknowledgement را می‌پوشاند. هزینه و throughput واقعی این مسیر هنوز load-test نشده‌اند.
- دو Compose استقرار volume اختصاصی telemetry-spool دارند. هیچ Compose استقراری اجرا نشد. صف یک مصرف‌کننده و یک مالک برای هر مسیر دارد؛ فایل قفل از مالک هم‌زمان دوم جلوگیری می‌کند.
- ظرفیت پر، خطای دیسک یا payload غیرقابل‌سریال‌سازی باعث رد پذیرش می‌شود. خطاهای ProcessTelemetryObject دیگر بلعیده نمی‌شوند. فایل خراب هنگام بازخوانی خطای آشکار می‌دهد و حذف خودکار ندارد.
- طبق تصمیم کاربر، شناسهٔ SHA-256 هر گزارش شامل meter، SID نشست، MID فریم، Object ID، داده و در صورت وجود زمان گزارش است. دو MID جدا حتی با payload یکسان دو گزارش می‌سازند؛ duplicate همان فریم در همان نشست پیش از parse در dispatcher حذف می‌شود. reconnect SID تازه دارد، پس بازفرستی که پس از reconnect برسد دوباره ثبت می‌شود؛ این پیامد انتخاب «هر MID جدا» است. ستون‌های nullable و unique-filtered index برای داده‌های قدیمی بدون شناسه حفظ شده‌اند.
- آزمون PostgreSQL `Durable_alarm_and_frozen_reports_replay_idempotently_after_database_commit` اکنون برای `B05C`, `B070` و `70EE` محتوای یکسان با MIDهای متفاوت می‌فرستد: هر MID یک ReportId و log مستقل دارد؛ اجرای دوبارهٔ همان batch هیچ log دیگری اضافه نمی‌کند. snapshotهای جاری همچنان یک ردیف به‌ازای دستگاه می‌مانند.
- گزارش‌های `B05CH`, `B070H` و `70EEH` اکنون در `DurableTelemetryReportBuffer` زیر مسیر `Telemetry:SpoolPath/reports` صف می‌شوند. payload و شناسهٔ پایدار پیش از پاسخ فریم روی دیسک ثبت و flush می‌شوند؛ worker تراکنشی پس از commit فایل را acknowledge می‌کند. `B070H` برای هر MID به‌عنوان `StatusReport` با payload خام hex ذخیره می‌شود؛ logهای تغییر وضعیت و رخداد از ReportId والد مشتق می‌شوند تا replay همان فریم idempotent بماند و MID جدا حذف نشود. سقف جداگانهٔ spool گزارش‌ها پیش‌فرض ۶۴ MiB است؛ مجموع سقف‌های دو صف فعلاً ۳۲۰ MiB است.
- سناریوی integration `Durable_spool_replay_after_commit_before_ack_survives_restart_without_double_aggregation` ابتدا اتصال ناموفق به localhost:55439 را پس از lease شبیه‌سازی می‌کند، فایل صف را حفظ می‌کند، سپس پس از بازگشت PostgreSQL commit می‌کند و restart میان commit و acknowledgement را با replay ایمن می‌سنجد. `Durable_alarm_and_frozen_reports_replay_idempotently_after_database_commit` برای `B05CH`, `B070H`, `70EEH` payload یکسان را با MIDهای جدا ثبت می‌کند و replay همان batch را تکرار می‌کند؛ MIDهای جدا logهای مستقل می‌سازند و replay رکورد اضافه نمی‌سازد. آزمون‌های صف گزارش بازیابی پس از reopen، حذف پس از acknowledgement و برخورد شناسه با payload متفاوت را می‌پوشانند.
- آزمون `Durable_spool_recovers_large_backlog_after_database_outage_and_restart` worker واقعی را با ۱۵۰ ورودی spool و DB ناموجود اجرا می‌کند تا دست‌کم سه retry رخ دهد؛ پس از توقف worker، باقی‌ماندن صف و خالی‌بودن DB تأیید می‌شود. worker جایگزین با PostgreSQL تست صف را در batchهای عملیاتی drain می‌کند و تعداد رکورد خام، SampleCountهای aggregation و حذف فایل‌ها پس از acknowledgement بررسی می‌شوند.
- آزمون `Slow_database_timeout_keeps_spooled_record_until_retry_succeeds` با trigger آزمایشی `pg_sleep(2)` و timeout یک‌ثانیه‌ای، timeout و retry worker را مشاهده می‌کند؛ spool تا رفع کندی باقی می‌ماند و سپس همان report ذخیره و acknowledge می‌شود.
- آزمون `ConcurrentMetersKeepAcceptedRecordsWhenSharedSpoolCapacityIsReached` دو producer کنتور را هم‌زمان زیر سقف ظرفیت spool اجرا می‌کند؛ ورودی‌های اضافه با خطای ظرفیت رد می‌شوند و فایل‌های پذیرفته‌شده بدون تکرار باقی می‌مانند. این آزمون مسیر TCP/dispatcher زیر backpressure را پوشش نمی‌دهد.
- migration اصلاحی روی volume تست نگه‌داری‌شده اعمال شد و suite روی آن **۱۳/۱۳ integration test** سبز شد؛ آزمون واقعی `FrameDispatcher` تأیید می‌کند پاسخ با Function Code نامرتبط یا دیررس، فرمان را تغییر نمی‌دهد. آزمون‌های protocol ثبت B05C پیش از پاسخ ادامه و جدایی MIDهای هم‌محتوا را می‌سنجند. آخرین نتیجهٔ protocol **۱۳۲/۱۳۲** و build WorkerService بدون warning/error است.
- **مرحلهٔ ۵ هنوز کامل نیست.** backlog بزرگ پس از outage/restart، سه retry با DB خاموش و timeout/بازیابی در DB کند اکنون در PostgreSQL تست بررسی شده‌اند؛ outage طولانی چنددقیقه‌ای، چندکنتوری در مسیر TCP/dispatcher، throughput و تنظیم batch/concurrency بر پایهٔ بار هنوز fault-injection یا load-test نشده‌اند. صف خراب عمداً حذف خودکار نمی‌شود و خطای آن تا اقدام عملیاتی پردازش را متوقف می‌کند. file index در startup از filesystem ساخته می‌شود؛ تغییر بیرونی فایل‌ها هنگام اجرای process پشتیبانی نمی‌شود.
- دستورالعمل تشخیصی غیرمخرب برای نگهداری نسخهٔ اصلی spool، بررسی روی کپی، بازیابی ورودی‌های سالم و پرهیز از حذف فایل خراب در `docs/telemetry-spool-operations-fa.md` ثبت شد. این راهنما ابزار quarantine/repair نیست و آزمون‌های بار و fault-injection مرحلهٔ ۵ را جایگزین نمی‌کند.
- هر دو worker دوام‌دار gaugeهای `telemetry.pipeline.degraded` و `telemetry.reports.pipeline.degraded` را عرضه می‌کنند: هنگام خطای پردازش batch برابر ۱ می‌شوند و پس از پردازش و acknowledgement موفق به صفر برمی‌گردند. این gauge مکمل counter retry است و به‌تنهایی سلامت کل API/TCP را نمی‌سنجد.

## مرحلهٔ شش — مسیر فرمان API تا پاسخ کنتور (در حال تکمیل)

- هر دو endpoint ساخت فرمان (`/requests` و `/commands`) اکنون به `CommandSubmissionService` مشترک متصل‌اند؛ تبدیل‌های مختص UI/API در endpoint می‌مانند، اما ایجاد ردیف‌های Pending و flag کنتور در یک مسیر و تراکنش انجام می‌شود.
- سرویس مشترک تعداد فرمان‌ها، شناسهٔ ۱۶بیتی، Function Code پشتیبانی‌شده، تک‌فرمانی بودن 07H/08H و طول payloadهای آن‌ها را کنترل می‌کند.
- هر دو API ساخت فرمان اکنون `Idempotency-Key` می‌خواهند. مقدار ورودی به‌صورت hash برای هر فرمان/جایگاه ذخیره می‌شود؛ درخواست هم‌کلید و هم‌محتوا همان tracking ID را برمی‌گرداند، استفادهٔ مجدد با محتوای متفاوت 409 است و unique index رقابت دو درخواست هم‌زمان را حل می‌کند.
- هر دو endpoint خام و هوشمند از `CommandObjectCatalog` مشترک استفاده می‌کنند؛ کنتور/شناسهٔ ناشناخته، mode/FunctionCode ناسازگار، طول اشتباه و قواعد `B055`, `70DA`, `200E` رد می‌شوند. لایهٔ scope برای نقش‌های `TenantReader`, `TenantOperator`, `SystemAdministrator` اضافه شده است: کد tenant باید دقیقاً به یک tenant فعال برسد؛ فهرست کنتورها، جزئیات/فهرست فرمان‌ها، ثبت فرمان و endpointهای firmware در scope محدود می‌شوند و Reader فقط GET/HEAD دارد. E2E با API key از نوع Reader، GET=200 و ثبت فرمان/آپلود firmware=403 را تأیید کرد؛ همچنین جداسازی tenant را بین tenant خودی و tenant دیگر بررسی کرد. upload فریمور سقف ۱۰۰ MiB، نسخهٔ محدود به حروف/ارقام/`-_`، نام فایل مستقل از ورودی کاربر، مسیر مبتنی بر شناسهٔ DB و cleanup فایل پس از شکست ذخیره دارد. E2E نام فایل و version دارای `../` را می‌فرستد و مسیر ذخیره‌سازی امن و cleanup را بررسی می‌کند. نوشتن `70F4H`/`70F5H` عمداً تا حل تعارض Word/Excel غیرفعال است.
- انقضای فرمان ارسال‌نشده اکنون وضعیت مستقل `QueueExpired` دارد؛ پس از timeout یا queue expiry، پرچم `HasPendingCommands` از وجود فرمان‌های Pending واقعی دوباره محاسبه می‌شود.
- آزمون PostgreSQL `Concurrent_command_submissions_with_same_idempotency_key_return_one_request` دو submit هم‌زمان، replay و استفادهٔ متعارض از همان کلید را بررسی می‌کند. آخرین integration suite **۱۳/۱۳** و protocol suite **۱۳۲/۱۳۲** سبز است؛ WorkerService build بدون warning/error دارد.
- اگر response به attempt فرمان نهایی‌شده برسد، dispatcher با Device, SID, sequence, function و status نهایی warning ساخت‌یافته می‌نویسد و response را نادیده می‌گیرد؛ نه وضعیت فرمان را باز می‌کند و نه payload را به فرمان دیگری نسبت می‌دهد. `Late_response_does_not_reopen_or_complete_finalized_command` این رفتار را روی PostgreSQL بررسی می‌کند.
- آزمون E2E `Authenticated_api_command_is_tracked_after_disconnect_then_completed_by_terminal_simulator` با WorkerService و PostgreSQL تست اجرا می‌شود: درخواست‌های بدون توکن 401 می‌گیرند؛ قرارداد 400 برای هدر idempotency مفقود، 409 برای استفادهٔ دوباره با محتوای دیگر و 202 برای ثبت معتبر، login نسخه‌دار، جداسازی tenant، ارسال کامل فرمان، قطع اتصال، reconnect با simulator و tracking نهایی `Succeeded` را بررسی می‌کند. `SentAt` فقط در fixture دیتابیس تست منقضی می‌شود تا آزمون منتظر فاصلهٔ ۳۰ثانیه‌ای retry نماند. تنظیمات آزمون به host/port/database/key/credentialهای test-only allowlist شده‌اند. تست دوم قطع وسط write و چهار حالت malformed frame را بررسی می‌کند؛ آخرین نتیجهٔ E2E **۵/۵**، protocol **۱۳۲/۱۳۲** و infrastructure **۱۳/۱۳** است.
- پیکربندی Compose عادی و سرور برای API key و login، role و tenant code می‌پذیرد؛ roleهای tenant-scoped باید به کد یک tenant فعال موجود اشاره کنند. نقش `SystemAdministrator` می‌تواند بدون tenant تنظیم شود. نمونهٔ متغیرها در `.env.example` است. هر دو Compose با مقادیر آزمایشی از نظر ساختاری معتبرند.
- قرارداد OpenAPI نسخهٔ `1.0.0` اکنون روی مسیرهای `/api/v1` هم ارائه می‌شود؛ مسیرهای `/api` به‌عنوان alias سازگاری حفظ شده‌اند. E2E، login نسخه‌دار، GET نسخه‌دار و 401 پیش از احراز هویت را بررسی می‌کند.
- مرحلهٔ ۶ هنوز باز است: چهار ارسال read زمان‌بندی‌شده روی اتصال ساکت و پاسخ در retryهای میانی تکمیل نشده‌اند. آزمون E2E قطع TCP پس از نوشتن بخشی از قاب فرمان را نیز پوشش می‌دهد؛ در آن حالت attempt برابر `WriteFailedUnknown` و فرمان `Pending` می‌ماند. retry فعلی فقط با گزارش بعدی کنتور فعال می‌شود؛ ارسال server-initiated بدون frame کنتور نیازمند تصمیم کاربر دربارهٔ قرارداد پروتکل است.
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
- E2E با WorkerService/PostgreSQL واقعی قطع پس از ارسال کامل، tracking حالت Pending/Sent، reconnect simulator، پاسخ read و نتیجهٔ `Succeeded` را بررسی می‌کند؛ همان تست دو attempt را می‌بیند. یازده سناریوی مستند (`success`, `crc-retry`, `resume`, `download-failure`, `install-failure`, `read-command`, `malformed-report`, `handshake-failure`, `sequence-failure`, `duplicate-report`, `invalid-object`) در `SimulatorOptions` آزموده می‌شوند. گزینه‌های `--socket-write-chunk-size` و `--socket-write-delay-ms` برای فرستادن فریم‌های simulator در قطعه‌های TCP اضافه شدند؛ آزمون `ReadCommandScenarioRespondsToServerRequestWithoutUsingServerPacketBuilder` قطعه‌های ۲‌بایتی با مکث ۱ms را در مسیر handshake/read/end می‌فرستد و آزمون Parse تنظیمات CLI را می‌سنجد. سرویس simulator در Compose تست با profile اختیاری `simulator` قابل اجراست؛ باید پیش از اجرا meter و فرمان read در DB تست آماده باشند. سناریوهای عمومی خرابی شبکه، چندکنتوری/بار، fixtureهای رسمی مستقل از server و پاسخ read/write/record مثبت/منفی گسترده هنوز باقی‌اند.
- آخرین نتیجهٔ مجموعهٔ پروتکل پس از افزودن سناریوی handshake failure: **۱۳۲/۱۳۲**؛ loopback فقط روی localhost اجرا شد.
- جدول `device_command_attempts` و migration مستقل اضافه شد: هر تلاش با session، sequence و وضعیت `Prepared` قبل از write ثبت می‌شود؛ پس از `FlushAsync` به `Sent` و در خطای write به `WriteFailedUnknown` تبدیل می‌شود. آزمون E2E با stream واسط، پنج بایت از قاب خروجی را روی TCP واقعی می‌نویسد و سپس خطا می‌دهد؛ دیتابیس `WriteFailedUnknown` را ثبت می‌کند و فرمان همچنان `Pending` است. جزئیات attemptها از GET فرمان دیده می‌شود. پاسخ با همان session و sequence به attempt تاریخی وصل می‌شود؛ بنابراین پاسخ دیررس تلاش قبلی، اگر قبل از نهایی‌شدن فرمان برسد، به همان فرمان می‌رسد و با sequence درخواست دیگری اشتباه نمی‌شود.
- تلاش‌های فرمان و idempotency migration نسخه‌دار دارند؛ PostgreSQL integration suite روی volume محلی حفظ‌شده و DB تازه هر دو **۸/۸** سبز شد. کانتینر تست در پایان هر اجرا متوقف و volume پایدار حفظ می‌شود.
- **مرحلهٔ ۶ هنوز کامل نیست:** ارسال API-to-TCP، tracking، جداسازی tenant، قطع اتصال پس از ارسال کامل و قطع TCP در میانهٔ socket write در E2E پوشش دارند؛ آخرین اجرای کامل در ۱۵ اکتبر ۲۰۲۶: **۱۳۲/۱۳۲ protocol، ۱۳/۱۳ infrastructure و ۵/۵ E2E**. retry read هنوز فقط با frame بعدی کنتور فعال می‌شود؛ قاعدهٔ چهار ارسال زمان‌بندی‌شده روی اتصال ساکت و پاسخ در retryهای میانی باقی است. retry خودکار write عمداً انجام نمی‌شود چون نتیجهٔ قطع ارتباط ممکن است مبهم و تکرار آن دارای اثر جانبی باشد.

## مرحلهٔ هفت — ممیزی عملیات حساس API (پیاده‌سازی پایه)

- endpointهای `/api/audit/events` و `/api/v1/audit/events` فقط برای `SystemAdministrator` رخدادهای `ApiAudit` را با `limit` حداکثر ۱۰۰ و cursor مبتنی بر شناسه ارائه می‌کنند؛ `ExceptionDetails` و دسته‌های دیگر لاگ برگردانده نمی‌شوند. درخواست نقش‌های دیگر 403 می‌گیرد و تلاش ردشده نیز audit می‌شود. API key مستقل اختیاری `API_ADMIN_KEY` با نقش ثابت SystemAdministrator اضافه شده؛ آزمون Compose از کلید test-only جدا استفاده می‌کند. آزمون کامل Compose در ۱۵ اکتبر ۲۰۲۶ پس از این تغییر سبز شد: Protocol ۱۳۶/۱۳۶، Infrastructure ۱۳/۱۳، E2E ۵/۵ و load اختیاری ۱ skip؛ retention داده‌ها همچنان باز است.

- پذیرش فرمان‌های ساده و گروهی و درخواست ارتقای فریمور، رویداد `ApiAudit` در `system_event_logs` می‌سازد. رویداد نوع عملیات، کنتور، شناسه/نتیجهٔ درخواست، نقش و tenant، IP و trace ID را دارد؛ payload فرمان، کلید idempotency، نام فایل و محتوای فایل فریمور را ثبت نمی‌کند.
- E2E هر سه مسیر حساس را بررسی می‌کند: ثبت فرمان خام، فرمان کاتالوگی و firmware؛ همچنین نبودن کلید idempotency و نام فایل ارسالی در پیام audit را assert می‌کند. رد احراز هویت/نقش فقط‌خواندنی نیز برای endpointهای حساس ثبت و در E2E بررسی می‌شود.
- درخواست‌های احراز‌شدهٔ حساس که با HTTP 400 یا 409 رد می‌شوند نیز audit می‌شوند؛ فقط route template، status، نقش/tenant، IP و trace ID ذخیره می‌شوند و بدنه، payload و کلید idempotency وارد رخداد نمی‌شود. E2E رد هدر idempotency مفقود و نبودن دادهٔ درخواست در audit را بررسی می‌کند.
- اجرای کامل Compose در ۱۵ اکتبر ۲۰۲۶: Protocol **۱۳۲/۱۳۲**، Infrastructure **۱۳/۱۳**، E2E **۵/۵** و load اختیاری **۱ skip**. سرویس‌های Worker و PostgreSQL فقط در Compose تست اجرا و بعد متوقف شدند.
- همهٔ mutationهای فعلی API—login موفق/ناموفق، ثبت فرمان تکی/گروهی و firmware—ممیزی می‌شوند؛ GETهای عادی و endpointهای health تغییر داده ندارند؛ دسترسی ردشده به audit برای ثبت تلاش، یک رویداد هشدار می‌نویسد. در حال حاضر endpoint مدیریتی برای tenant/user در API وجود ندارد. دسترسی رخدادهای audit اکنون فقط به SystemAdministrator محدود است و E2E آن را می‌سنجد؛ مرحلهٔ هفت به‌خاطر تعیین و آزمون سیاست retention داده‌ها هنوز باز است.

## مرحلهٔ نه — سنجش ظرفیت TCP و تله‌متری (پیشرفت جزئی)

- Compose بار جداگانه با volumeهای `aria-sanjesh-mdm-load-*`، پورت‌های loopback مجزا، سقف ۶۰۰۰ اتصال TCP و idle timeout برابر ۹۰۰ ثانیه ساخته شد. runner پیش از هر اتصال، فقط connection string/host/port/AES ثابت و test-only را می‌پذیرد.
- `MeterLoadTests.Five_thousand_simulated_meters_connect_and_persist_one_telemetry_report_each` در PostgreSQL 17 و WorkerService واقعی ۵۰۰۰ کنتور synthetic و session هم‌زمان را تأیید می‌کند. cohortها، cadence، مدت و concurrency از متغیرهای test-only قابل تنظیم‌اند؛ تعداد گزارش مورد انتظار از profile محاسبه و چاپ می‌شود. active PostgreSQL clients و spool depth هر ۲۵۰ms نمونه‌گیری می‌شوند.
- اجرای baseline پس از تنظیم‌پذیرشدن profile در ۱۵ اکتبر ۲۰۲۶: **۱/۱**؛ profile پیش‌فرض ۱۰۰۰/۱۵۰۰/۲۵۰۰ meter با cadence ۵/۱۰/۲۰ ثانیه، concurrency برابر ۴۰ handshake و ۲۵۰ report؛ ۵۰۰۰ اتصال هم‌زمان و ۱۴۵۰۰ گزارش؛ initial handshake **۳۶۲٫۸/s** (p50 **۹۹٫۳ms**، p95 **۱۷۳٫۲ms**)؛ reconnect **۹۵۰۰** با نرخ **۱۳۱٫۱/s** (p50 **۵۷٫۸ms**، p95 **۱۳۵٫۵ms**)؛ ارسال **۱۰۹٫۴/s**؛ چرخهٔ report p50 **۱۲۹۸٫۶ms** و p95 **۱۵۱۴٫۷ms**؛ persist **۸۸٫۳/s**؛ ingest p50 **۵۱۹٫۱ms** و p95 **۹۴۷٫۷ms**؛ drain **۳۱٫۷۱s**؛ peak اتصال DB **۴۴/۳۰۰**؛ peak spool **۹۳۸۴**؛ خطا **۰**. cadence هدف ۲۰ثانیه‌ای در عمل **۷۲٫۴s** شد.
- اجرای غیرپیش‌فرض همان روز برای آزمودن تنظیمات: cohortهای ۵۰۰/۱۰۰۰/۳۵۰۰ با cadence ۱۰/۲۰/۲۰ ثانیه، concurrency برابر ۶۰ handshake و ۳۰۰ report؛ **۱۰۵۰۰ گزارش** بدون خطا؛ schedule **۵۲٫۶s**؛ reconnect **۵۵۰۰**؛ ارسال **۱۱۰٫۲/s**؛ persist **۹۴٫۲/s**؛ cycle p95 **۱۸۱۶٫۸ms**؛ ingest p95 **۹۴۶٫۶ms**؛ drain **۱۶٫۱۵s**؛ peak اتصال DB **۶۳/۳۰۰** و spool **۴۳۸۶**. این profile بار کمتری از baseline دارد و مقایسهٔ مستقیم ظرفیت محسوب نمی‌شود.
- آزمایش هم‌بار با cohortهای پیش‌فرض، concurrency handshake=۱۰۰ و report=۲۵۰: ۱۴۵۰۰ گزارش بدون خطا، schedule **۷۱٫۰s** (در برابر baseline ۷۲٫۴s)، reconnect **۱۳۳٫۷/s**، report cycle p95 **۱۶۴۶٫۳ms**، persist **۸۶٫۱/s**، peak اتصال DB **۹۶/۳۰۰** و spool **۹۶۰۱**. افزایش concurrency handshake cadence را عملاً حل نکرد.
- آزمایش هم‌بار handshake=۱۰۰ و report=۴۰۰: schedule **۶۸٫۶s**، اما report cycle p95 به **۲۳۱۰٫۷ms** رسید؛ persist **۸۳٫۸/s**، peak اتصال DB **۱۰۲/۳۰۰** و spool **۱۰۶۸۶**. خطا صفر بود، ولی ازدحام گزارش و بار DB بیشتر شد؛ این تنظیم به‌عنوان راه‌حل ظرفیت انتخاب نشد.
- آزمایش هم‌بار handshake=۱۰۰ و report=۵۰۰ در Compose load جدا: ۵۰۰۰ نشست و **۱۴۵۰۰ گزارش**، خطا صفر؛ schedule **۷۰٫۱s** در برابر هدف ۲۰s، report cycle p95 **۲۹۱۹٫۲ms**، persist **۸۱٫۶/s**، peak DB **۱۰۲/۳۰۰** و spool **۱۱۰۰۰**. نسبت به concurrency=۴۰۰ کندتر شد؛ نقطهٔ خطا/سقف اتصال پیدا نشد، اما افت کارایی روشن است و ظرفیت توافق‌شده تعیین نشده است.
- نمونه‌برداری یک‌ثانیه‌ای قبلی با profile پیش‌فرض (runner ۵۲ نمونه، Worker ۵۴ و PostgreSQL ۵۶): peak CPU runner **۲۸۷٫۷۹٪**، Worker **۲۳۸٫۱۱٪** و PostgreSQL **۱۵۲٫۵۰٪**؛ peak RAM runner **۵۳۴٫۳MiB**، Worker **۲۳۵٫۸MiB** و PostgreSQL **۱۷۷٫۷MiB**. درصد CPU می‌تواند از ۱۰۰٪ بیشتر شود چون به چند هسته نسبت داده می‌شود. Compose بار سقف PostgreSQL را فقط در تست از پیش‌فرض ۱۰۰ به ۳۰۰ تغییر می‌دهد؛ این عدد تنظیم production نیست.
- مرحلهٔ نه باز است: اجرای طولانی‌تر، مرحله‌بندی دقیق load برای رعایت cadence، نقطهٔ اشباع/خطا، peak CPU/RAM زمان‌مند، pool utilization زمان‌مند و fault زیر بار هنوز اندازه‌گیری نشده‌اند.
