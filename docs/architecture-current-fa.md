# معماری جاری سامانه

این دیاگرام وضعیت source را در ۲۴ نوامبر ۲۰۲۶ نشان می‌دهد. فایل PDF موجود در `Protocol Docs/` مرجع معماری هدف است؛ این دیاگرام جریان پیاده‌سازی جاری را مستند می‌کند. تفکیک فعلی مرحله‌ای و commit‌نشده است: پروژهٔ `WaterMeterServer.Configuration` تنظیمات runtime مربوط به Gateway/Protocol را نگه می‌دارد؛ `WaterMeterServer.WebApi` endpointها و middleware احراز هویت را دارد؛ و `WorkerService` هنوز composition root و میزبان هر دو بخش است.

```mermaid
flowchart LR
    Meter[کنتور / Terminal]
    Client[کاربر API]
    Tcp[TcpServer]
    Parser[FrameParser و Protocol]
    Session[SessionManager singleton]
    Dispatcher[FrameDispatcher]
    TelemetryBuffer[صف بادوام telemetry/report]
    TelemetryWorker[TelemetryBatchProcessor و DurableTelemetryReportProcessor]
    Api[WaterMeterServer.WebApi endpoints و auth middleware]
    GatewayOptions[WaterMeterServer.Configuration GatewayRuntimeOptions]
    FrameProcessor[IFrameProcessor]
    Submit[CommandSubmissionService]
    Timeout[CommandTimeoutWorker]
    Firmware[Firmware storage]
    Db[(PostgreSQL)]
    Audit[system_event_logs / ApiAudit]

    Meter <-->|TCP frames| Tcp
    GatewayOptions --> Tcp
    GatewayOptions --> Parser
    Tcp --> Parser --> Session --> FrameProcessor --> Dispatcher
    Dispatcher --> TelemetryBuffer --> TelemetryWorker --> Db
    Dispatcher <--> Db
    Client --> Api --> Submit --> Db
    Api --> Audit
    Timeout --> Db
    Db --> Dispatcher
    Api --> Firmware
    Firmware --> Dispatcher
```

## مرزهای اجرا

- **TCP و پروتکل:** `WaterMeterServer.Networking/TcpServer.cs` اتصال‌ها، buffering و shutdown را مدیریت می‌کند و پردازش فریم را از طریق `IFrameProcessor` می‌گیرد؛ `WaterMeterServer.Protocol` قاب‌بندی و parsing را مستقل از ذخیره‌سازی نگه می‌دارد. تنظیمات Gateway/Protocol در `WaterMeterServer.Configuration/GatewayRuntimeOptions.cs` خوانده و اعتبارسنجی می‌شوند.
- **نشست و dispatch:** `SessionManager` به‌صورت singleton در process ثبت شده است. `FrameDispatcher` handshake، telemetry، فرمان و FOTA را هماهنگ می‌کند. state نشست در حافظهٔ همان process است.
- **دوام telemetry:** ورودی‌های telemetry/report در bufferهای محلی بادوام صف می‌شوند و workerها آن‌ها را در PostgreSQL persist/aggregate می‌کنند. spool روی volume محلی کانتینر نگهداری می‌شود؛ backup دیتابیس به‌تنهایی backup فایل‌های spool و firmware نیست.
- **هویت گزارش:** `ReportId` گزارش‌ها با شناسهٔ کنتور، نشست، MID فریم، Object ID و payload ساخته می‌شود. طبق تصمیم پروژه، MIDهای متفاوت گزارش‌های جدا هستند، حتی اگر payload یکسان باشد؛ تکرار همان فریم در همان نشست از cache پاسخ حذف می‌شود. گزارش تکراری که پس از reconnect با SID تازه برسد ممکن است گزارش تازه محسوب شود.
- **Metrics:** exporter Prometheus مسیر `/metrics` را فقط با `Observability:MetricsEnabled=true` و Bearer token مستقل فعال می‌کند؛ پیش‌فرض خاموش است. thresholdهای alert هنوز تعیین نشده‌اند.
- **API و فرمان:** routeها، login، health و middleware نقش/tenant در پروژهٔ `WaterMeterServer.WebApi` هستند. resolve کردن tenant/operating-unit از طریق `IApiAccessResolver`، اعتبارسنجی نشست Bearer از طریق `IApiSessionValidator` و ذخیرهٔ ممیزی عملیات حساس از طریق `IApiAuditWriter` به Infrastructure سپرده شده‌اند. مسیر مدیریت Tenant از Application service و `ITenantRepository` و فهرست رخدادهای audit از query کاربردی و reader زیرساخت می‌گذرد؛ سایر endpointهای دامنه و عملیات login هنوز مستقیماً به `WaterMeterDbContext` وابسته‌اند. هر دو endpoint ثبت فرمان به `CommandSubmissionService` مشترک می‌رسند؛ HTTP 202 یعنی درخواست پذیرفته شده و نتیجهٔ کنتور هنوز Pending می‌تواند باشد.
- **Timeout و retry فرمان:** worker وضعیت فرمان‌های منقضی را به‌روز می‌کند. readهای 04/07/08 حداکثر چهار ارسال کل، با فاصلهٔ ۳۰ ثانیه روی همان اتصال زنده دارند؛ هر attempt ثبت مستقل می‌شود. write خودکار تکرار نمی‌شود.
- **Firmware و audit:** فایل firmware در storage جداگانه نگهداری می‌شود و مسیر/درخواست در PostgreSQL است. رخدادهای پایهٔ عملیات حساس API در `system_event_logs` ثبت می‌شوند. `DataRetentionWorker` حذف دسته‌ای را هر ۲۴ ساعت با دوره‌های ۹۰/۳۰/۳۶۵/۳۶۵/۳۶۵/۳۶۵ روز برای system event، communication، telemetry خام، raw record، frozen و alarm/event اجرا می‌کند؛ `Retention:Enabled=false` آن را غیرفعال می‌کند.

## محدودیت‌های معماری جاری

ماژول Configuration تنظیمات runtime Gateway/Protocol، HTTP/traffic، اتصال دیتابیس و migration startup، مسیر/capacity spool را پوشش می‌دهد و binding بخش retention را انجام می‌دهد؛ اعتبارسنجی دامنه‌ای retention در Application می‌ماند. middleware محافظ `/metrics` اکنون در WebAPI است. کد شبکه فقط TCP دارد و UDP نمودار هنوز پیاده‌سازی نشده است. PostgreSQL یک dependency مشترک برای API و WorkerService است؛ مرزبندی schemaهای کامل کاربران/اولتراسونیک هنوز در محدودهٔ فعلی نیست. endpoint `/healthz` liveness HTTP را نشان می‌دهد. `/readyz` فقط اتصال PostgreSQL را با timeout دوثانیه‌ای بررسی می‌کند؛ سلامت صف و تحویل TCP را تضمین نمی‌کند. instrumentهای retry، persistence و spool از طریق exporter اختیاری `/metrics` ارائه می‌شوند؛ این endpoint سلامت end-to-end صف و TCP را تضمین نمی‌کند.
