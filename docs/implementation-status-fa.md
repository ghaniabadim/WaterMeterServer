# وضعیت اجرای نقشه‌راه

آخرین بررسی: ۱۴۰۵/۰۷/۲۱ (۱۳ اکتبر ۲۰۲۶)

## وضعیت محیط و مخزن

- مخزن روی شاخهٔ `main` است و دو commit محلی جلوتر از `origin/main` قرار دارد.
- پیش از این بررسی، تغییرات گستردهٔ tracked و چند فایل untracked در مخزن وجود داشت؛ این تغییرات در این نوبت بازنویسی یا پاک نشدند.
- .NET SDK نسخهٔ `10.0.112` و Docker Engine نسخهٔ `29.8.2` در ترمینال کاربر تأیید شدند. داخل اجرای محدود workspace نیز SDK قابل اجرا بود؛ برای ارتباط با daemon و socket آزمون، دسترسی محدود محیط لازم بود.
- `docker compose --env-file /dev/null -f docker-compose.yml config` با مقادیر آزمایشی محلی معتبر بود. هیچ فایل env یا مقدار محرمانه‌ای خوانده یا چاپ نشد.
- هیچ اتصال یا تغییری روی VPS یا دیتابیس عملیاتی انجام نشد.

## راستی‌آزمایی پس از نصب ابزارها

- `dotnet build WaterMeterServer.WorkerService/WorkerService.csproj --no-restore -m:1 -nodeReuse:false`: در آخرین اجرا موفق و بدون هشدار؛ ارجاع تکراری `Microsoft.Extensions.Hosting` حذف شد.
- `dotnet test WaterMeterServer.Protocol.Tests/WaterMeterServer.Protocol.Tests.csproj --no-restore -m:1 -nodeReuse:false`: آخرین اجرا ۸۰ تست موفق و بدون شکست.
- `dotnet build WaterMeterServer.slnx`: ناموفق به علت `NETSDK1100`؛ پروژهٔ `WaterMeterServer.FotaClient` برای Windows هدف‌گذاری شده و build روی Linux به `EnableWindowsTargeting` نیاز دارد.
- تلاش مجدد با `-p:EnableWindowsTargeting=true` وارد restore طولانی شد و به علت معطل‌ماندن restore لغو شد؛ build کامل solution تأیید نشده است.
- برای حل مانع Linux، `WaterMeterServer.FotaClient.csproj` به‌صورت شرطی `EnableWindowsTargeting=true` می‌گیرد. این تغییر اجازهٔ cross-targeting روی Linux را می‌دهد اما برنامه همچنان Windows Forms و Windows-only است. تأیید build پروژه پس از دریافت Windows Desktop targeting pack لازم است؛ restore این بسته در محیط فعلی معطل شد و لغو شد.
- دسترسی Docker daemon با مجوز sandbox تأیید شد؛ هنوز محیط PostgreSQL تست یا integration test اجرا نشده است.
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
- `RecordPayloadParser` و `RecordResponseParser` اضافه شدند: رکورد `B06BH` با طول ۲۵، signed 24-bit، timestamp معتبر BCD و پاسخ `07H/08H` با object ID در offset ۱۱، count در ۱۳ و داده از offset ۱۴ parse می‌شود. طول ناقص/اضافی رد می‌شود.
- آزمون framing شامل partial، coalesced، noise prefix، CRC، Tail، PKCS#7 و CRC fixture؛ plus map تله‌متری، BCD و پاسخ رکورد است.
- `FrameParser` اکنون به‌طور آزمون‌شده type، version و Control Domain بیرونی نامعتبر را رد می‌کند.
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
- آزمون‌های unit قفل per-meter، هم‌زمانی SID و reset نشست را پوشش می‌دهند. آزمون‌های dispatcher نیز فریم SID قدیمی، replay پاسخ duplicate در همان نشست و رد MID/frame number عقب‌رفته یا جهشی را بررسی می‌کنند. تعارض قاعدهٔ MID در سند همچنان ابهام پروتکل است و نباید به‌عنوان الزام قطعی ثبت شود.
- handshake تکراری روی همان اتصال اکنون SID معتبر همان connection را دوباره پاسخ می‌دهد و نشست/سوکت خودش را جایگزین نمی‌کند. تست مستقلی برای این رفتار افزوده شد.
- آزمون مستقیم dispatcher نشان می‌دهد فریم transport با SID نشست جایگزین‌شده پاسخ پایان با termination=`01` می‌گیرد؛ آزمون socket قطع TCP وسط فریم نیز graceful shutdown را تأیید می‌کند.
- ارجاع تکراری `Microsoft.Extensions.Hosting` از `WorkerService.csproj` حذف شد؛ پس از restore تازه، build بدون هشدار موفق شد.
- پس از تغییر retry و concurrency، **۸۸/۸۸ تست پروتکل و ۳/۳ integration سبز**؛ build WorkerService موفق و بدون هشدار.
- آزمون socket برای رد پیکربندی بافری که حتی یک فریم حداکثری را جا نمی‌دهد اضافه شد. آزمون‌های socket واقعی سقف اتصال، idle timeout، shutdown، handshake معتبر/ردشده، جایگزینی، هم‌زمانی/تکرار و قطع وسط فریم را می‌پوشانند. مرحلهٔ سه نزدیک معیار خروج است، اما رفتار pause/resume زیر بار پرتراکم هنوز اندازه‌گیری نشده؛ قفل‌های per-meter تا عمر singleton در حافظه می‌مانند.

## یافته‌های بررسی اولیه

- گزارش پایهٔ مرحلهٔ صفر و گزارش مرحلهٔ یک موجودند؛ گزارش وضعیت سراسری پیش از این بررسی وجود نداشت.
- Compose تست جداگانه و migrationهای EF در بررسی اولیه پیدا نشدند؛ Compose تست اکنون اضافه و در مرحلهٔ چهار توضیح داده شده است.
- `Program.cs` در نسخهٔ اولیهٔ این بررسی `EnsureCreatedAsync()` را فراخوانی می‌کرد؛ اکنون آن فراخوانی حذف و migration در startup پشت گزینهٔ صریحی قرار گرفته است.
- فرمان‌ها در API با وضعیت `Pending` پذیرفته می‌شوند، اما کارگر timeout فعلی مهلت دو دقیقه‌ای دارد و retry سه‌بارهٔ ۳۰ ثانیه‌ایِ تعریف‌شده در نقشه‌راه را پیاده‌سازی نمی‌کند.
- هنوز آزمون اجرایی، simulator مستقل عمومی، تست‌های API/tenant و تست بار در این بررسی اجرا نشده‌اند.

## محدودیت و گام بعد

ترتیب نقشه‌راه همچنان برقرار است. Compose تست PostgreSQL و migration اولیه روی DB خالی تأیید شده‌اند؛ ارتقای schema قبلی هنوز به baseline قابل‌اعتماد و تطبیق drift نیاز دارد. تست full-solution نیز باید با پشتیبانی هدف‌گیری Windows یا build انتخابی پروژه‌های Linux حل شود. هیچ‌کدام از این نتایج به‌تنهایی مجوز انتشار روی VPS نیستند.

## ادامهٔ کار

این سند وضعیت فعلی و نتایج راستی‌آزمایی را ثبت می‌کند. معیارهای نهایی نقشه‌راه برآورده نشده‌اند. migration روی دیتابیس تست خالی سبز است، اما baseline/ارتقای schema قدیمی، durable telemetry، چرخهٔ retry فرمان، authorization مبتنی بر tenant، simulator کامل، fault/e2e/load tests و runbook تحویل همچنان بازند. انتشار روی سرور عملیاتی جدا از این کار محلی است.

## مرحلهٔ چهار — schema، migration و مدل داده (پیشرفت جزئی؛ ارتقای schema قبلی باز)

- migration اولیهٔ EF با نام `20261013171107_InitialSchema` و `WaterMeterDbContextModelSnapshot` تولید شد. مدل snapshot با `migrations has-pending-model-changes` بررسی شد و تغییر مدلِ ثبت‌نشده ندارد.
- migration افزایشی `20261013182628_AddCommandAttemptAndRevision` ستون‌های `AttemptCount` و `Revision` را با default صفر و index جست‌وجوی فرمان‌های منتظر افزود.
- Compose تست مستقل `docker-compose.test.yml` اضافه شد: PostgreSQL 17، پورت loopback برابر 55432، نام پروژه و volume مستقل `aria-sanjesh-mdm-test-*` و credential مخصوص تست. Compose با `config -q` معتبر است؛ کانتینر برای آزمون‌ها بالا و پس از آن متوقف می‌شود؛ volume تست حفظ می‌شود. Runner با دستور محلی `dotnet test` اجرا می‌شود و هنوز در Compose تعریف نشده است.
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
- معیار ارتقای schema موجود هنوز کامل نیست: ساختار live قبلی به‌صورت محلی/آفلاین قابل تأیید کامل نبود و migration initial را نباید کورکورانه روی DB دارای جدول اجرا کرد. Compose تست نیز فعلاً PostgreSQL دارد و runner/seed خودکار ندارد.

## بازبینی انتقال وضعیت پاسخ فرمان

- `ProcessCommandResponseObject` موفقیت ذخیره را به state machine برمی‌گرداند. پاسخ ناقص، نامرتبط یا خطای ذخیره باعث خروج از `SendingCommand` نمی‌شود؛ افزایش SequenceNumber پس از موفقیت SaveChanges انجام می‌شود.
- آزمون رگرسیون `FrameDispatcher_TruncatedCommandResponseKeepsWaitingForResponse` از مسیر عمومی DispatchAsync تأیید می‌کند پاسخ کوتاه حالت انتظار، sequence و شمارهٔ فریم سرور را تغییر نمی‌دهد. اجرای تازهٔ مجموعهٔ پروتکل: ۸۹/۸۹ موفق؛ diff check موفق.
- چهار ارسال زمان‌بندی‌شده روی اتصال ساکت هنوز پیاده/آزمون نشده است. CanRetry و انتخاب مجدد ردیف در گزارش بعدی به‌تنهایی معیار retry نقشه‌راه را برآورده نمی‌کنند. شمارش attempt قبل از socket write و ثبت مستقل هر تلاش نیز هنوز باز است.

## پیشرفت ذخیرهٔ تله‌متری

- `TelemetryBatchProcessor` دیگر batch را پس از سه خطای DB کنار نمی‌گذارد؛ همان batch تا موفقیت نگه داشته و با backoff حداکثر ۳۰ ثانیه retry می‌شود. مکث پنج‌ثانیه‌ای پس از batch موفق حذف شد.
- درج خام و تجمیع داخل تراکنش صریح انجام می‌شوند. رکوردهایی با کلید `(DeviceId, RecordedAt)` موجود، در retry دوباره aggregate نمی‌شوند؛ تکرار همان کلید درون batch نیز حذف می‌شود.
- `ReplayingCommittedTelemetryBatchDoesNotIncreaseAggregates` یک batch تکراری را با دو DbContext مستقل روی PostgreSQL اجرا و تعداد خام و SampleCount هر سه تجمیع را بررسی می‌کند. نتیجهٔ مجموعهٔ integration: ۴/۴ موفق؛ build WorkerService بدون هشدار و خطا؛ diff check موفق.
- معیار دوام هنوز کامل نیست: batch و صف در حافظه‌اند و در restart از دست می‌روند؛ هویت پایدار گزارش پس از reconnect، spool دیسکی، دیسک پر و fault injection قطع DB هنوز بازند. وجود رکورد خراب دائمی می‌تواند تخلیهٔ صف را متوقف کند. تست فعلی بازپخش commit موفق را پوشش می‌دهد، نه تمام سناریوهای commit مبهم شبکه.

## صف دیسکی تله‌متری — پیاده‌سازی اولیه

- `DurableTelemetryBuffer` به DI سرویس متصل شد. هر رکورد ابتدا در فایل موقت نوشته و Flush(true) می‌شود، سپس با rename به فایل JSON آماده منتقل می‌شود؛ Pop فقط خواندن است و حذف با Acknowledge پس از commit انجام می‌شود. مسیر با `Telemetry:SpoolPath` و سقف با `Telemetry:MaxSpoolBytes` تنظیم می‌شود (پیش‌فرض ۲۵۶ MiB).
- دو Compose استقرار volume اختصاصی telemetry-spool دارند. هیچ Compose استقراری اجرا نشد. صف یک مصرف‌کننده و یک مالک برای هر مسیر دارد؛ فایل قفل از مالک هم‌زمان دوم جلوگیری می‌کند.
- ظرفیت پر، خطای دیسک یا payload غیرقابل‌سریال‌سازی باعث رد پذیرش می‌شود. خطاهای ProcessTelemetryObject دیگر بلعیده نمی‌شوند. فایل خراب هنگام بازخوانی خطای آشکار می‌دهد و حذف خودکار ندارد.
- آزمون‌های `DurableTelemetryBufferTests` بازیابی رکورد خوانده‌شده ولی تأییدنشده پس از dispose/reopen، حذف پس از acknowledgement و رد ظرفیت را پوشش می‌دهند. مجموعه پروتکل ۹۱/۹۱ موفق؛ build WorkerService بدون هشدار؛ Compose اصلی و diff check موفق.
- معیار نهایی دوام هنوز اثبات نشده: آزمون kill واقعی فرایند، قطع برق/دوام rename در filesystem، fault DB هم‌زمان با spool، هویت گزارش پس از reconnect، صف آلارم/فریز، متریک و بار انبوه باقی‌اند. شمارش حجم با پیمایش فایل‌ها انجام می‌شود و باید تحت بار اندازه‌گیری شود. فایل‌های موقت ناشی از crash پذیرفته‌شده محسوب نمی‌شوند و سیاست پاکسازی آن‌ها هنوز لازم است.
