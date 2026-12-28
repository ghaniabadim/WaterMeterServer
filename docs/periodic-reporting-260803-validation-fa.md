# اعتبارسنجی گزارش دوره‌ای مطابق 260803

تاریخ اجرا: ۱۶ دسامبر ۲۰۲۶. تسک میزیتو: `6b229aba56c522b45ca25e89` در پروژهٔ MDM آریا سنجش.

## نسخه و روش اجرا

شاخهٔ کاری `fix/periodic-reporting-260803` بر پایهٔ `e689b5680060aaebf468088d6d5867e7b0250250` است. تغییرات این شاخه هنوز commit نشده‌اند؛ بنابراین شناسهٔ نسخهٔ immutable یا artifact قابل انتشار وجود ندارد. baseline قبل از تغییر، همان commit پایه بود. آزمون متمرکز baseline روی آن: ۷۴ موفق، صفر شکست.

تست‌ها در ۱۶ دسامبر ۲۰۲۶ با .NET 10 و PostgreSQL 17 disposable اجرا شدند. برای تست‌های DB از `docker-compose.test.yml` با project و volumeهای یکتا، Worker و runner ساخته‌شده از working tree، و cleanup همان project استفاده شد؛ هیچ دستگاه یا DB عملیاتی هدف نبود.

## نتیجه

- تست متمرکز `TelemetryParserTests|DurableTelemetryBufferTests`: ۷۶ موفق، صفر شکست. موارد شامل بردار ۵۰‌بایتی 70F2، رد طول نادرست بدون ACK، واحد/آفست فیلد حجم مجاز دوره، dedupe تکرار همان payload در نشست با MID متفاوت، و خواندن رکورد spool نسخهٔ ۱ بدون اختراع مقدار فیلد جدید است.
- PostgreSQL ایزوله، آزمون‌های replay پس از commit مبهم، بازیابی backlog پس از قطعی DB و restart، و بازیابی report spool: ۳ موفق، صفر شکست.
- E2E API روی PostgreSQL تازه و Worker محلی: آزمون `Meter_provisioning_listing_assignment_and_tenant_scope_work` موفق شد؛ assertion جدید مقدار `currentPeriodAllowedVolumeLiters` را در snapshot monitoring و فهرست telemetry بررسی کرد.
- مسیر واحد TCP→PostgreSQL→API روی Worker واقعی Compose و PostgreSQL 17 ایزوله: `PeriodicReportFlowsFromTcpThroughPostgresToTelemetryApi` موفق شد (۱/۱). فریم ۵۰‌بایتی 70F2 با مقدار مستقل ۵‌بایتی ارسال شد؛ مقدار تبدیل‌شده به لیتر در DB ثبت و همان مقدار از API خوانده شد.
- `scripts/test-local-backup-restore.sh`: موفق؛ نتیجه `database=restored spool=restored firmware=restored`. اجرای نخست به‌علت readiness زودهنگام `pg_isready` پیش از آماده‌شدن دیتابیس مقصد شکست خورد؛ check به query واقعی `SELECT 1` روی دیتابیس موردنظر تغییر کرد و اجرای مجدد موفق شد. آزمون فقط markerهای synthetic را بین volumeهای disposable کپی/بازیابی می‌کند.
- `git diff --check`: موفق.

این اجراها مسیر parser، spool/durability/replay، backup/restore synthetic و گزارش سالم از socket واقعی تا DB و خواندن همان مقدار از API را پوشش می‌دهند. آزمون backup/restore سازگاری backup زنده و هم‌زمان DB و spool، restore دادهٔ عملیاتی یا rollback نسخه را ثابت نمی‌کند.

## تطبیق قرارداد

- سند فعال `Protocol Docs/*260803.docx`، پیوست A.1، جدول 70F2 در صفحهٔ ۱۶: طول ۵۰ بایت؛ offset 24، طول ۵، حجم مجاز دورهٔ جاری با واحد ۱۰ لیتر؛ offset 33، طول ۵، ماندهٔ مجاز جداگانه با همان واحد. مقدار جدید در مدل به لیتر تبدیل و با نام مستقل نگهداری می‌شود.
- همان سند، §4.2 و §7.2: انتظار ۳۰ ثانیه و سه retry به رفتار کنتور تعلق دارد؛ این مقادیر سیاست retry سرور تلقی نشده‌اند.
- همان سند، پیوست B.2.1.1، صفحهٔ ۲۰: نمونهٔ مرجع برای 70F2 طول `31H` (۴۹) نشان می‌دهد که با A.1 همان سند ناسازگار است.
- سند آرشیوی `Protocol Docs/*260416.docx`، پیوست A.1، صفحهٔ ۱۶: طول ۴۹ و فیلد offset 24 چهار بایت است. parser اکنون این نقشهٔ قدیمی را نیز می‌پذیرد؛ در این قالب `CurrentPeriodAllowedVolumeLiters` تهی می‌ماند، چون فیلد پنج‌بایتی نسخهٔ 260803 در آن وجود ندارد.
- Excel `Protocol Docs/Overseas water meter - Iranian electromagnetic water meter - Data IDV04_20260203.xlsx` و `docs/protocol-contract-matrix-fa.md`: طول ۴۹ را نشان می‌دهند و برای 0027H مقدار ۴ بایت/لیتر ذکر می‌کنند. این منابع اختلاف را مستند می‌کنند، اما firmware واقعی را اثبات نمی‌کنند.

اختلاف اثبات‌شده: A.1 نسخهٔ 260803 قالب ۵۰‌بایتی را تعریف می‌کند؛ نسخهٔ آرشیوی 260416 و بردار B.2.1.1 قالب ۴۹‌بایتی را. یک capture رمزگشایی‌شده با CRC معتبر نیز قالب ۴۹ را نشان داد. parser هر دو نقشه را بر اساس طول می‌پذیرد؛ فیلد پنج‌بایتی حجم مجاز دورهٔ جاری فقط در قالب ۵۰‌بایتی پر می‌شود و رکوردهای ذخیره‌شدهٔ قدیمی بازتفسیر نمی‌شوند.

## دروازهٔ انتشار

در ۱۶ دسامبر ۲۰۲۶ کاربر مقصد را محیط تست `185.231.115.240` با کانتینر `aria-sanjesh-mdm-test_worker-test_1`، پورت‌های 25080/25502 و PostgreSQL میزبان روی 55432 معرفی کرد. پس از ارائهٔ `docs/deployment-runbook-fa.md`، دسترسی SSH فقط‌خواندنی طبق همان فایل با `root` و پورت 2222 برقرار شد. مشاهدهٔ VPS: کانتینر هدف فعال با image `aria-mdm-api:locations-public-20261212`، image ID `sha256:5944ac942bd53762bb003deaa4ef19cf26175505657bd159f1697fb2c7006549`، restart policy `unless-stopped` و دو volume پایدار برای spool و firmware است. کانتینر labelهای Compose ندارد. فایل‌های Compose پیدا‌شده در `/opt/water-meter-test` به‌عنوان مالک قطعی کانتینر هدف احراز نشدند. PostgreSQL تست healthy بود و پورت میزبان 55432 را روی loopback دارد.

انتشار انجام نشد. runbook ارائه‌شده خودش اجرا را مشروط به تأیید مسیر authoritative، محل مستقل backup و restore عملیاتی DB و spool می‌کند؛ بخش محدودیت‌ها نیز این‌ها را هنوز نیازمند تأیید مالک سرویس می‌داند. `/opt/backups` روی همان filesystem ریشه (`/dev/vda1`) است، بنابراین مستقل نیست. نسخهٔ فعلی و کانتینر rollback پیش از انتشار قابل‌شناسایی‌اند، اما این مورد جای backup مستقل/قابل‌بازیابی را نمی‌گیرد. هیچ فایل یا کانتینری روی VPS تغییر نکرد، migration اجرا نشد و هیچ ادعای liveness/readiness یا دریافت گزارش دستگاه آزمایشی از VPS مطرح نیست. پس از آماده‌شدن مقصد backup مستقل و احراز روش restore هماهنگ DB/spool، باید سازگاری migration با schema واقعی نیز پیش از انتشار اثبات شود.

در پی درخواست تکمیل مراحل runbook، preflight فقط‌خواندنی تکمیلی در ۱۶ دسامبر انجام شد: دیسک‌های VPS فقط `vda` برای دادهٔ اصلی و `vda15` برای EFI را نشان می‌دهند؛ مقصد مستقل backup در حال حاضر mount نشده است. network label کانتینر project را `aria-sanjesh-mdm-test` معرفی می‌کند، اما خود کانتینر labelهای Compose ندارد و فایل Compose دقیق متناظر با سرویس جاری در مسیرهای بررسی‌شده پیدا نشد. migration history پایگاه دادهٔ تست تا `20261210090000_BackfillUsageFromPeriodicTelemetry` است؛ migration جدید `20261216120000_AddCurrentPeriodAllowedVolumeTelemetry` هنوز اجرا نشده است. چون مقصد backup مستقل/restore عملیاتی و تعریف authoritative اجرا موجود نیست، ساخت artifact، انتقال image، تغییر سرویس یا اجرای migration انجام نشد.
