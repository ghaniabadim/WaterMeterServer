# آمادگی تحویل و عملیات — وضعیت محلی

این سند وضعیت کد و روش‌های قابل‌آزمون محلی را ثبت می‌کند؛ دستورالعمل تغییر VPS یا دیتابیس عملیاتی نیست. محیط اجراشده برای اعتبارسنجی این گزارش، Composeهای تست و داده‌های synthetic بوده‌اند.

## Schema و migration

EF model در `WaterMeterServer.Infrastructure/Persistence/WaterMeterDbContext.cs` است؛ migrationهای نسخه‌دار در `WaterMeterServer.Infrastructure/Persistence/Migrations/` نگهداری می‌شوند. فهرست جاری:

1. `20261013171107_InitialSchema`
2. `20261013182628_AddCommandAttemptAndRevision`
3. `20261014120000_AddStableReportIds`
4. `20261014150000_AddDeviceCommandAttempts`
5. `20261014170000_RepairDeviceCommandAttemptSessionId`
6. `20261014200000_AddCommandIdempotency`
7. `20261015090000_AddRetentionIndexes`
8. `20261024120000_AddApiUsersAndSessions`
9. `20261026160000_AddSubscribersAndOperatingUnits`
10. `20261027140000_AddCommandRequester`
11. `20261027160000_AddDeviceModels`
12. `20261028180000_SeedElectromagneticCapabilities`
13. `20261028210000_AddDeviceSettingSnapshots`
14. `20261029170000_AddDeviceCommunicationModuleCode`
15. `20261112120000_AddRoleDefinitions`
16. `20261112150000_AddRoleAssignmentsAndPermissions`
17. `20261113100000_AddCommandAndFirmwarePermissions`
18. `20261113200000_AddSubscriberContactChannels`
19. `20261113210000_AddApiUserProfileFields`
20. `20261113220000_AddApiUserLifecycle`
21. `20261113230000_AddOperatingUnitLocationFields`
22. `20261113233000_AddMeterManagementFields`
23. `20261114110000_RequireInitialPasswordChange`
24. `20261114130000_AddTenantHierarchyAndUserMemberships`
25. `20261114150000_RebuildUsageBucketsInTenantTimeZone`
26. `20261114170000_AddUniqueTenantCode`
27. `20261216120000_AddCurrentPeriodAllowedVolumeTelemetry`

Compose تست `Database__ApplyMigrationsOnStartup=true` دارد و روی DB خالی اجرا شده است. Compose عادی و Compose سرور مقدار پیش‌فرض `false` دارند. اگر گزینه روی startup فعال شود، برنامه migrationهای ثبت‌شده را با `MigrateAsync` اجرا می‌کند و safety check migration اولیه را اعمال می‌کند. اجرای موفق روی DB خالی، اثبات upgrade از schema عملیاتی legacy نیست؛ snapshot قابل‌اعتماد از آن schema هنوز در دسترس نیست. پیش از هر upgrade از دیتابیس موجود، baseline و تطبیق schema لازم است.

### Volume تست پایدار پس از اجرای ناموفق ۱۴ نوامبر ۲۰۲۶

پیش از اصلاح Compose، نام volumeها با مقدار ثابت `aria-sanjesh-mdm-test-*` تعیین می‌شد و تغییر project name آن را عوض نمی‌کرد. در تلاش اولیه برای آزمون، worker روی volume پایدار تست بالا آمد و migrationها را تا `20261114150000_RebuildUsageBucketsInTenantTimeZone` اعمال کرد؛ migration یکتایی بعدی به‌علت duplicate Tenant شکست خورد. worker و DB متوقف شدند؛ volumeها حذف یا rollback نشدند. migration بازسازی، جدول‌های daily/monthly را از hourly می‌سازد. پس از توقف clean، snapshot فیزیکی فعلی از هر سه volume در `/tmp/mdm-test-postmigration-w18n42/` گرفته شد و archiveها در پوشهٔ دسترسی 700 نگهداری می‌شوند. DB archive با PostgreSQL 17 در volume جدا restore و بالا آمد؛ نتیجهٔ کپی: آخرین migration همان `20261114150000`, تعداد Tenant برابر ۸، یک گروه کد تکراری و شمار hourly/daily/monthly برابر `0/0/0` بود. SHA-256 فایل‌ها: `postgres-data.tar.gz` برابر `9d3ce31720e4228ec96a66140aff4268a9caf3a558e44a4184f50db3b8fdd3f6`، `worker-spool.tar.gz` برابر `841830d35536aefee0fe01a9464516187927c82b554c2199b3584d1922a8b02b` و `firmware-data.tar.gz` برابر `38a7bed2aeebdc6946586f62bd7e92aa9774ddd8174a3eecc6822c648200ae35`. این snapshot وضعیت پس از migration را حفظ می‌کند و restore آن تأیید شده؛ چون پیش از migration گرفته نشده، دادهٔ قبلی daily/monthly را بازیابی نمی‌کند. تا بررسی مالک داده، از volume اصلی استفاده یا آن را reset نکنید.

برای پیشگیری، Compose تست اکنون نام volume را از `COMPOSE_PROJECT_NAME` می‌سازد و `scripts/run-isolated-docker-test-suite.sh` هر suite را با project یکتا اجرا و volumeهای همان اجرا را در cleanup حذف می‌کند. نام پیش‌فرض `aria-sanjesh-mdm-test` همچنان همان volume پایدار قدیمی را انتخاب می‌کند؛ اجرای manual با project یکتا نیز ایزوله است. `TEST_VOLUME_PREFIX` فقط برای override صریح باقی مانده است. این تغییر نام volume موجود را عوض یا وضعیت آن را اصلاح نمی‌کند.

## Backup و restore برای Compose محلی

نمونهٔ زیر فقط برای دیتابیس محلیِ Compose عادی است. ابتدا سرویس‌ها را بالا بیاورید و سپس dump را بگیرید؛ backup را قبل از `down` تهیه کنید:

```sh
docker compose up -d --wait
docker compose exec -T postgres sh -c 'pg_dump -U "$POSTGRES_USER" "$POSTGRES_DB"' \
  > ./watermeter-local-backup.sql
test -s ./watermeter-local-backup.sql
```

restore را فقط به یک PostgreSQL تازه و خالی که مختص restore آزمایشی است انجام دهید؛ فرمان زیر را روی دیتابیس Compose موجود یا دارای جدول اجرا نکنید. dump باید از source مورداعتماد باشد:

```sh
docker compose exec -T postgres sh -c \
  'psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" "$POSTGRES_DB"' \
  < ./watermeter-local-backup.sql
```

پس از اتمام کار، سرویس‌ها را بدون حذف volumeها متوقف کنید:

```sh
docker compose down
```

این dump فقط PostgreSQL را پوشش می‌دهد؛ volumeهای `firmware-data` و `telemetry-spool` جدا هستند. برای تمرین محلیِ بازیابی هر سه جزء در volumeهای مستقل و disposable، `./scripts/test-local-backup-restore.sh` را اجرا کنید. این اسکریپت PostgreSQL ساختگی را dump می‌گیرد، markerها را از volumeهای spool و firmware آرشیو می‌کند، هر سه را به volumeهای تازه برمی‌گرداند و markerها را می‌خواند؛ cleanup فقط container، network و volumeهای دارای شناسهٔ یکتای همان اجرا را حذف می‌کند. اجرای محلی در ۱۴ نوامبر ۲۰۲۶ موفق شد (`database=restored`, `spool=restored`, `firmware=restored`) و با exit code صفر پایان یافت. آزمون، انتقال پایهٔ artifactها را بررسی می‌کند، اما سازگاری زمانی backup زندهٔ دیتابیس با spool/firmware، حجم واقعی، مجوزها، کلیدها، restore عملیاتی یا rollback نسخه را اثبات نمی‌کند؛ راهبرد backup/restore عملیاتی هنوز نیازمند طراحی و آزمون است. فایل dump ممکن است دادهٔ حساس داشته باشد؛ آن را در Git یا پوشهٔ اشتراکی commit نکنید.

### بازبینی VPS در ۱۴ نوامبر ۲۰۲۶

- مسیر `/opt/backups` حدود ۲۸۲ MiB فایل دارد؛ metadata شامل ۱۷ فایل backup از ۱ اکتبر تا ۱۴ نوامبر است. هیچ cron یا systemd timer برای backup/retention پیدا نشد؛ timer روزانهٔ `dpkg-db-backup` مربوط به خود سیستم‌عامل است، نه دیتابیس MDM. بنابراین retention خودکار تعریف نشده و حذف دستی انجام نشد.
- `/opt/backups` و Docker روی یک filesystem یعنی `/dev/vda1` هستند؛ کل دیسک ۴۹ GiB است و در بررسی ۲۱ GiB آزاد داشت. `lsblk` دیسک دادهٔ ثانویه نشان نداد؛ این مسیر از نظر filesystem پشتیبان مستقل محسوب نمی‌شود.
- هفت فایل backup متعلق به root با مجوز `644` بودند، از جمله archiveهای secrets و container inspect. محتوای archiveها خوانده نشد؛ مجوز این فایل‌ها به `600` تغییر کرد. اکنون ۱۷ فایل backup همگی `600` هستند؛ محتوای backup تغییر نکرد.
- چون backupهای موجود به محیط تست مربوط‌اند و dump فعلی dev هنوز جداگانه تهیه/restore نشده، پیش از migration dev باید مقصد پشتیبان خارج از filesystem سرویس فراهم شود و بازیابی همان dump تأیید شود. انتقال dump dev به میزبان محلی در بازبینی خودکار مجاز نشد؛ تا تعیین مقصد موردتأیید، backup یا migration dev انجام نشده است.

## Rollback و recovery

rollback نسخهٔ برنامه باید با سازگاری schema بررسی شود. در وضعیت فعلی، migration از schema legacy روی snapshot عملیاتی آزمایش نشده و runbook rollback عملیاتی وجود ندارد. روش بازیابی قابل‌آزمون فعلی، restore dump در DB محلی تازه و تطبیق application/tests روی آن است؛ `down -v` جایگزین rollback نیست و فقط volumeهای test project disposable را حذف می‌کند.

## Security و API audit

- API key و login اولیه از configuration می‌آیند؛ مقدار secret را در source، log، README، shell history مشترک یا Compose committed نگذارید. فایل‌های `.env`/`.env.server` محلی‌اند.
- ساخت مدیریتی کاربر گذرواژهٔ تصادفی ۳۲ نویسه‌ای با الزام ترکیب حروف/عدد/نماد ایجاد می‌کند؛ مقدار آن فقط یک‌بار در پاسخ create می‌آید، در دیتابیس یا فهرست کاربران نگهداری/برگردانده نمی‌شود و حساب در ورود نخست باید آن را عوض کند. UI باید آن را فقط روی HTTPS یک‌بار نمایش دهد و در log یا storage ذخیره نکند؛ E2E رد رمز مبتنی بر شمارهٔ همراه، ورود با رمز موقت و عدم افشای آن در فهرست را تأیید می‌کند.
- endpointهای API scope نقش و tenant فعال دارند؛ Reader فقط GET/HEAD مجاز است. E2E کنترل جداسازی tenant، نقش Reader و ثبت فرمان/firmware را بررسی می‌کند.
- audit فعلی عملیات پذیرفته‌شدهٔ فرمان و firmware، ردهای authentication/role/tenant، ردهای حساس HTTP 400/409 و نتیجهٔ login موفق/ناموفق را در `system_event_logs` ثبت می‌کند. رخداد login فقط action/result، scope موفق، IP و trace ID را دارد؛ username، password و access token ثبت نمی‌شوند. بدنه و payload درخواست در rejection audit درج نمی‌شود.
- job پاکسازی دسته‌ای برای رخدادها، communication logs، تله‌متری خام، raw records و گزارش‌های frozen/alarm در PostgreSQL تست ایزوله آزموده شده است. سیاست مصوب به‌ترتیب system event، communication، telemetry خام، raw record، frozen و alarm/event برابر ۹۰/۳۰/۳۶۵/۳۶۵/۳۶۵/۳۶۵ روز است؛ appsettings پایه فعال، فاصلهٔ اجرا ۲۴ ساعت و batch برابر ۱۰۰۰ است. این تغییر فقط در source/config محلی است؛ VPS و دادهٔ عملیاتی دست‌نخورده‌اند. برای توقف پاکسازی، `Retention:Enabled=false` تنظیم شود.
- مسیرهای `/api/audit/events` و `/api/v1/audit/events` فقط برای `SystemAdministrator` رخدادهای `ApiAudit` را صفحه‌بندی‌شده برمی‌گردانند؛ جزئیات exception و سایر دسته‌های لاگ expose نمی‌شوند. نقش‌های tenant-scoped پاسخ 403 می‌گیرند و تلاش ردشده ثبت می‌شود. API key مدیر سیستم با `API_ADMIN_KEY` اختیاری و مستقل از کلید معمولی تنظیم می‌شود.

## Health، metrics و alerting

- `/healthz` liveness فرایند HTTP را می‌دهد. `/readyz` با timeout دوثانیه‌ای فقط اتصال PostgreSQL را بررسی می‌کند و در عدم دسترسی، پاسخ 503 بدون جزئیات credential می‌دهد؛ وضعیت spool/worker یا تحویل TCP را جداگانه probe نمی‌کند. E2E مسیر سالم هر دو endpoint را بررسی می‌کند؛ آزمون عملی روی PostgreSQL آزمایشیِ متوقف‌شده 503 برای `/readyz` و هم‌زمان 200 برای `/healthz` گرفت و پس از بالا آمدن DB، `/readyz` دوباره 200 شد.
- `TelemetryBatchProcessor`, `DurableTelemetryReportProcessor` و spoolها `System.Diagnostics.Metrics` برای retry، latency، degraded state، تعداد/حجم/سن spool و rejection تعریف می‌کنند. محتوای JSON spool ناسازگار به زیرپوشهٔ `quarantine` منتقل و حفظ می‌شود؛ متریک‌های `telemetry.spool.quarantined.records/bytes` و `telemetry.reports.spool.quarantined.records/bytes` آن را نشان می‌دهند. بایت‌های قرنطینه‌شده در محدودیت ظرفیت منظور می‌شوند و نیاز به بررسی/بازیابی دستی دارند.
- exporter سازگار با Prometheus برای .NET `Meter`ها اضافه شده است. endpoint برابر `/metrics` است، پیش‌فرض خاموش می‌ماند و فقط با `Observability:MetricsEnabled=true` و Bearer token مستقل با حداقل ۳۲ بایت فعال می‌شود. کلید معمول API یا کلید مدیر برای scrape استفاده نمی‌شود. Npgsql connection count/max نیز با pool name ثابت `AriaSanjeshMDM` صادر می‌شود تا connection string در label متریک ظاهر نشود. Compose تست از token ساختگی اختصاصی استفاده می‌کند؛ E2E رد anonymous/توکن غلط، وجود gauge صف و pool و نبود password در خروجی را تأیید می‌کند.
- اتصال Prometheus در محیط استقرار باید با `Authorization: Bearer` و `credentials_file` انجام شود و token فقط در secret manager بماند. alert rule و threshold عمداً تعریف نشده‌اند چون SLO، سقف backlog و حد تاخیر هنوز از سوی مالک سرویس تصویب نشده‌اند؛ تعریف alerting و ثبت time-series بلندمدت pool utilization همچنان باز است.
- اجرای report concurrency=۱۰۰۰ در Compose load جداگانه: ۵۰۰۰ session هم‌زمان و ۱۴۵۰۰ report بدون خطا؛ handshake اولیه **۳۰۵٫۲/s**، reconnect **۱۳۵٫۰/s**، ارسال **۱۳۴٫۴/s**، cycle p95 **۵۵۱۷٫۴ms**، persist **۱۲۲٫۴/s**، drain **۱۰٫۶۲s**، pool Worker **۴۲/۱۰۰**، peak DB **۴۴/۳۰۰** و spool **۵۵۰۰** بود. cadence هدف ۲۰ ثانیه در عمل **۷۰٫۴s** شد. هدف نرخ بار/تأخیر توافق نشده است؛ این یک run موفق با اندازه‌گیری‌های موجود است و ظرفیت پایدار یا SLO را اثبات نمی‌کند.
- baseline Compose ایزوله با concurrency handshake/report برابر ۴۰/۲۵۰، ۵۰۰۰ session هم‌زمان و ۱۴۵۰۰ report را بدون خطا persist کرد؛ نرخ persist **۸۸٫۳/s**، peak spool **۹۳۸۴** و peak اتصال DB **۴۴/۳۰۰** بود. cadence هدف ۲۰ ثانیه در اجرا **۷۲٫۴ ثانیه** شد. سه آزمایش هم‌بار با handshake=۱۰۰ و report=۲۵۰/۴۰۰/۵۰۰ به‌ترتیب schedule **۷۱٫۰/۶۸٫۶/۷۰٫۱s**، cycle p95 برابر **۱۶۴۶٫۳/۲۳۱۰٫۷/۲۹۱۹٫۲ms** و persist برابر **۸۶٫۱/۸۳٫۸/۸۱٫۶ گزارش‌برثانیه** داشتند؛ در report=۵۰۰ peak اتصال DB **۱۰۲/۳۰۰** و spool **۱۱۰۰۰** بود. هیچ‌کدام خطا ندادند، اما افزایش concurrency کارایی را بدتر کرد و cadence ۲۰ثانیه‌ای محقق نشد. profile غیرپیش‌فرض ۱۰۵۰۰ report با cadence متفاوت است و مقایسهٔ ظرفیت محسوب نمی‌شود. نمونه‌برداری یک‌ثانیه‌ای قبلی با profile baseline peak CPU runner/Worker/PostgreSQL را **۲۸۷٫۷۹٪/۲۳۸٫۱۱٪/۱۵۲٫۵۰٪** و peak RAM را **۵۳۴٫۳/۲۳۵٫۸/۱۷۷٫۷MiB** نشان داد. این خروجی ظرفیت مشاهده‌شده است، نه SLO تأییدشده.
- اجرای مجدد baseline در ۱۴ نوامبر ۲۰۲۶ با پشتهٔ load ایزوله و stream پیوستهٔ Docker stats: ۵۰۰۰ اتصال هم‌زمان و ۱۴۵۰۰ گزارش بدون خطا؛ handshake **۱۶۷٫۱/s** (p50 **۲۰۶٫۱ms**، p95 **۳۸۹٫۵ms**)، reconnect **۷۵٫۴/s** (p50 **۱۵۱٫۲ms**، p95 **۲۷۷٫۹ms**)، ارسال **۷۸٫۱/s**، cycle p95 **۳۳۶۸٫۳ms**، persist **۷۴٫۴/s**، ingest p95 **۹۴۳٫۹ms**، drain **۹٫۲۲s**، DB peak **۴۴**، Worker pool **۴۲/۱۰۰** و spool peak **۴۱۶۹** بود. cadence هدف ۲۰s در عمل **۱۲۶٫۰s** شد. CPU peak runner/Worker/PostgreSQL **۹۹٫۸۹٪/۹۹٫۶۰٪/۹٫۴۷٪** و RAM **۷۲٫۲/۹۷٫۰/۹۷٫۲MiB** بود (۵۳۳ نمونه). همهٔ گزارش‌ها پایدار شدند، اما CPU Worker اشباع و cadence نقض شد؛ این run ظرفیتِ بدون خطا را برای یک profile نشان می‌دهد، نه رعایت cadence، SLO یا ظرفیت تولید.
- مقایسهٔ همسان handshake=۱۰۰/report=۲۵۰ با pool=۱۰۰ و pool=۳۰۰: schedule به‌ترتیب **۷۳٫۳ و ۷۰٫۵s**، cycle p95 **۲۳۹۸٫۶ و ۱۵۶۶٫۶ms** و persist **۱۲۳٫۵ و ۱۳۰٫۸/s** بود؛ هر دو ۱۴۵۰۰ گزارش را بدون خطا ثبت کردند. در pool=۳۰۰ مقدار peak Worker pool برابر **۹۹/۳۰۰** و peak DB برابر **۱۰۴** ماند؛ CPU peak runner/Worker/PostgreSQL حدود **۹۳٫۰۳٪/۹۶٫۷۳٪/۹۳٫۲۲٪** بود. افزایش pool بخشی از تأخیر چرخه را کم کرد، اما زمان schedule همچنان بیش از سه برابر هدف ۲۰s است. این دو اجرا profile کوتاه‌اند و ظرفیت پایدار یا علت قطعی bottleneck را ثابت نمی‌کنند.

## خروجی‌های معتبر و باز

- اجرای Compose استاندارد در ۱۵ اکتبر ۲۰۲۶ پس از افزودن quarantine: Protocol **۱۶۲/۱۶۲**، Infrastructure **۲۲/۲۲** و E2E **۶ موفق، ۱ اختیاری skip**. E2E رد anonymous/توکن اشتباه، scrape gauge مجاز `/metrics`، gaugeهای quarantine، متریک‌های Npgsql و نبود password در exposition را بررسی می‌کند. load اختیاری جداگانه در همان تاریخ با concurrency report=۱۰۰۰، ۱۴۵۰۰ گزارش را بدون خطا ثبت کرد؛ نرخ persist **۱۲۲٫۴/s** و زمان schedule **۷۰٫۴s** بود؛ این نتیجه تاریخی است و cadence هدف ۲۰s محقق نشده است.
- بازاجرای کامل Compose در ۱۵ اکتبر ۲۰۲۶ پس از اصلاح عمر قفل‌های handshake: Protocol **۱۷۲/۱۷۲**، Infrastructure/PostgreSQL **۲۳/۲۳** و E2E **۶ موفق، ۱ آزمون بار اختیاری skip**. همهٔ سرویس‌های تست در پایان متوقف شدند و volumeها حفظ شدند؛ آزمون بار اختیاری در این اجرا اجرا نشد.
- اجرای کامل Compose پس از اصلاح فریم‌های تست پاسخ فرمان، پوشش result codeهای write و تزریق‌پذیرشدن delay retry، ۱۵ اکتبر ۲۰۲۶: Protocol **۱۷۳/۱۷۳**، Infrastructure/PostgreSQL **۳۴/۳۴** و E2E **۶ موفق، ۱ تست بار اختیاری skip**. spool testها schedule مجازی ۱۳۲ثانیه‌ای را بدون sleep دیواری طی کردند؛ سرویس‌های test در پایان متوقف شدند و volumeها حفظ شدند.
- سنجش بار طولانی‌تر در Compose مستقل load با ۵۰۰۰ meter، cohortهای ۱۰۰۰/۱۵۰۰/۲۵۰۰، cadenceهای ۵/۱۰/۲۰s، duration هدف ۶۰s و handshake/report concurrency برابر ۱۰۰/۲۵۰: همهٔ **۳۳٬۵۰۰** گزارش بدون خطا persist شدند. schedule واقعی **۲۰۸٫۷s**، handshake اولیه **۲۲۳٫۳/s**، reconnect **۱۳۶٫۶/s**، ارسال **۱۳۵٫۴/s**، persist **۱۳۲٫۲/s**، cycle p95 **۱۸۲۵٫۶ms**، drain **۵٫۹۶s**، DB peak **۱۰۳/۳۰۰** و Worker pool **۱۰۰/۱۰۰** بود؛ spool peak **۴۶۹۴**. CPU/RAM اوج runner **۹۹٫۱۱٪/۶۵٫۴MiB**، Worker **۹۸٫۲۶٪/۹۶٫۰MiB** و PostgreSQL **۹۹٫۰۷٪/۴۱٫۲MiB** ثبت شد (۵۹۵ نمونه برای هر کانتینر). cadence ۶۰ثانیه‌ای محقق نشد و این یک run ظرفیت پایدار را ثابت نمی‌کند.
- اجرای profile ۱۲۰ثانیه‌ای همان ۵۰۰۰ meter با timeout کلی runner برابر ۶۰۰s: **۳۹٬۸۰۰/۳۹٬۸۰۰** گزارش، خطای صفر؛ reconnect **۱۲۹٫۷/s**، persist **۱۲۷٫۶/s**، cycle p95 **۲۰۸۸٫۵ms**، drain **۷٫۲۱s**، schedule **۲۶۸٫۴s**، DB peak **۱۰۳/۳۰۰**، Worker pool **۱۰۰/۱۰۰**، spool peak **۵۹۸۹**. CPU/RAM اوج runner **۹۱٫۰۵٪/۹۸٫۳MiB**، Worker **۹۹٫۶۸٪/۷۲٫۷MiB** و PostgreSQL **۹۸٫۸۹٪/۳۸٫۵MiB** (۶۸۲ نمونه) بود. گزارش آخرین اجرای کامل به‌عنوان evidence یک profile ثبت شده، ولی cadence ۱۲۰s رعایت نشد و ظرفیت پایدار یا SLO نیست.
- اجرای اولیهٔ همین profile با timeout پیش‌فرض ۳۰۰s هنگام ارسال گزارش لغو شد؛ profile جداگانه با ۳۶٬۸۰۰ گزارش مورد انتظار و handshake/report=40/250 نیز در مرحلهٔ reconnect timeout شد. timeout کلی load runner اکنون تنظیم‌پذیر است (پیش‌فرض ۳۰۰، سقف ۹۰۰s) و از timeout حداکثر ۳۰۰s هر simulator مستقل است.
- آخرین اجرای هم‌بار با concurrency handshake/report برابر ۱۰۰/۵۰۰ از stream پیوستهٔ Docker stats استفاده کرد و صفر خطا داشت: schedule **۷۲٫۵s**، cycle p95 **۳۷۰۷٫۲ms**، pool Worker **۱۰۰/۱۰۰**، DB **۱۰۲/۳۰۰** و spool **۴۵۹۱**. ۲۸۷ نمونه برای هر کانتینر ثبت شد؛ peak CPU runner/Worker/PostgreSQL **۹۹٫۵۱٪/۹۴٫۲۶٪/۹۹٫۱۷٪** و peak RAM **۹۵٫۶/۹۳٫۷/۷۲٫۵ MiB** بود. این یک profile و یک اجراست و مبنای SLO یا ظرفیت تضمین‌شده نیست.
- سه تکرار سریالی از profile baseline با ۵۰۰۰ اتصال/۱۴۵۰۰ گزارش در ۱۵ اکتبر ۲۰۲۶: هر سه بدون خطا؛ schedule **۷۱٫۷/۶۹٫۰/۷۲٫۴s**، report cycle p95 **۱۵۸۳٫۱/۱۴۶۲٫۸/۱۵۳۵٫۴ms**، persist **۱۲۹٫۷/۱۳۵٫۱/۱۲۸٫۵/s**، peak DB **۴۴** و pool Worker **۳۴–۴۱/۱۰۰**. cadence بیست‌ثانیه‌ای در هیچ اجرا محقق نشد (میانگین schedule **۷۱٫۰s**). این تکرارها پراکندگی یک profile کوتاه را نشان می‌دهند، نه ظرفیت تضمین‌شده.
- fault-run آزمایشی با همان بار، PostgreSQL را پس از ثبت ۱۴۱۰۰/۱۴۵۰۰ گزارش ۱۰ ثانیه pause کرد؛ پس از unpause تمام گزارش‌ها ثبت شدند، خطا صفر، drain **۱۷٫۶۹s**، spool peak **۵۲۰۰** و Worker pool **۱۰۰/۱۰۰** بود. این نتیجه بازیابی پس از outage کوتاه در مرحلهٔ drain را پوشش می‌دهد؛ اتصال ساکت کنتورها و outage طولانی جداگانه‌اند.
- بازیابی spool پایدار گزارش نیز جداگانه روی PostgreSQL تست شد: ۱۵۰ گزارش B064 هنگام DB outage در spool باقی ماندند و پس از restart worker همگی persist شدند؛ suite کامل Infrastructure/PostgreSQL **۲۳/۲۳** موفق بود. این آزمون outage محدود و backlog گزارش را می‌پوشاند، نه outage طولانی یا تضمین ظرفیت production.
- اجرای profile سه‌دقیقه‌ای load در ۱۵ اکتبر ۲۰۲۶: ۵۰۰۰ meter و **۹۰٬۵۰۰/۹۰٬۵۰۰** گزارش، خطای صفر، reconnect **۱۳۰٫۷/s**، persist **۱۳۰٫۰/s** و schedule واقعی **۶۵۴٫۰s** در برابر هدف ۱۸۰s. peak CPU runner/Worker/PostgreSQL **۹۱٫۳۷٪/۹۹٫۷۲٪/۹۹٫۴۶٪** و RAM **۵۹٫۸/۹۸٫۸/۸۹٫۵MiB** بود (۱۴۸۳ نمونه). این اجرای test-only نشان می‌دهد cadence هدف رعایت نشد؛ ظرفیت/SLO production از آن نتیجه نمی‌شود.
- دستور Compose load: `./scripts/run-docker-load-test.sh`. این wrapper فقط container/volumeهای دارای project `aria-sanjesh-mdm-load` را reset می‌کند.
- migration اولیه فقط DB خالی را پوشش می‌دهد؛ upgrade legacy، alerting، ثبت بلندمدت time-series و سنجش pool در profileهای متنوع، backup کامل همهٔ volumeها و rollback نسخه در production باز هستند.
- retry read روی اتصال ساکت طبق تصمیم محصول هر ۳۰ ثانیه تا چهار ارسال کل انجام می‌شود؛ E2E همان TCP را تا retry دوم و پاسخ کنتور بررسی می‌کند. پس از چهار تلاش، command timeout می‌شود و idle timeout معمول اتصال اعمال می‌شود.
