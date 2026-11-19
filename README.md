# Aria Sanjesh MDM

سرور TCP برای کنتورهای آب الکترومغناطیسی، API مدیریت فرمان، ذخیره‌سازی PostgreSQL و ابزارهای شبیه‌سازی. محدودهٔ فعلی پروتکل راه‌دور V0.3 است؛ جزئیات وضعیت و موارد باز در [نقشه‌راه](docs/agent-implementation-roadmap-fa.md) و [گزارش وضعیت](docs/implementation-status-fa.md) آمده است.

## پیش‌نیاز

- .NET SDK 10 برای build/test پروژه‌های سرور و پروتکل
- Docker Engine و Docker Compose plugin برای اجرای PostgreSQL و آزمون‌های ایزوله
- Windows برای build و اجرای `WaterMeterServer.FotaClient` (WinForms)

## Build و آزمون سریع

از ریشهٔ مخزن:

```sh
dotnet restore WaterMeterServer.slnx
dotnet build WaterMeterServer.WorkerService/WorkerService.csproj
dotnet test WaterMeterServer.Protocol.Tests/WaterMeterServer.Protocol.Tests.csproj
```

برای اجرای suite کامل PostgreSQL و API-to-TCP با project و volumeهای جداگانه:

```sh
./scripts/run-isolated-docker-test-suite.sh
```

اجرای دستی با نام project یکتا نیز volumeهای مستقل می‌سازد. wrapper prefix را از شناسهٔ هر اجرا تعیین می‌کند و از مقدار محیطی `TEST_VOLUME_PREFIX` تأثیر نمی‌گیرد. نام project ثابت `aria-sanjesh-mdm-test` را فقط برای استفادهٔ عمدی از volume تست ذخیره‌شده به‌کار ببرید.

آزمون بار ۵۰۰۰ کنتور از Compose، دیتابیس و volumeهای جداگانه استفاده می‌کند. wrapper قبل از اجرا فقط volumeهای disposable همان پروژهٔ load را reset می‌کند:

```sh
./scripts/run-docker-load-test.sh
```

راهنمای جزئی‌تر در [آزمون Docker](docs/local-docker-test-fa.md) است.

## اجرای محلی با Docker

برای اجرای محلی، از `.env.example` یک `.env` بسازید و همهٔ مقادیر نمونه را با secrets مستقل و آزمایشی جایگزین کنید:

```sh
cp .env.example .env
# .env را ویرایش کنید و مقادیر CHANGE_ME را جایگزین کنید
docker compose up --build -d
docker compose logs -f water-meter-server
```

سرویس API مسیر liveness یعنی `/healthz`، مسیر وابستگی DB یعنی `/readyz` و API نسخه‌دار `/api/v2` را ارائه می‌کند؛ `/api/v1` و `/api` برای سازگاری فعال‌اند. قرارداد اتصال در [راهنمای API فرانت](docs/frontend-api-contract-fa.md) و [OpenAPI v2](docs/openapi-v2.yaml) است. TCP و API روی پورت‌های تنظیم‌شده در `.env` گوش می‌دهند. migration در Compose عادی خاموش است. برای دیتابیس خالی و محلی می‌توان `APPLY_DATABASE_MIGRATIONS_ON_STARTUP=true` را صریحاً فعال کرد؛ برای دیتابیسی که قبلاً schema یا داده دارد، ابتدا snapshot و تطبیق مستقل لازم است.

پاکسازی retention با `Retention:*` تنظیم می‌شود، اما به‌طور پیش‌فرض خاموش است و دوره‌های هر دسته صفر هستند. پیش از فعال‌سازی باید مالک داده مدت نگهداری را برای لاگ‌ها، تله‌متری و رکوردهای خام مشخص کند؛ شرح تنظیم‌ها در [راهنمای Compose تست](docs/local-docker-test-fa.md) آمده است.

فرمان `docker compose down` سرویس‌های محلی را متوقف می‌کند و volumeها را نگه می‌دارد. `down -v` داده‌های volumeها را حذف می‌کند؛ آن را فقط برای پروژهٔ تستی که volumeهایش disposable هستند اجرا کنید. راهنمای backup/restore محلی و محدودیت‌های عملیاتی در [آمادگی تحویل و عملیات](docs/operations-readiness-fa.md) آمده است.

## پایش metrics

endpoint اسکرپ Prometheus روی `/metrics` به‌صورت پیش‌فرض غیرفعال است. برای فعال‌سازی، `Observability__MetricsEnabled=true` و `Observability__MetricsBearerToken` مستقل (حداقل ۳۲ بایت) را از secret manager به WorkerService بدهید؛ scrape باید با `Authorization: Bearer` انجام شود. از API keyها برای scrape استفاده نکنید. alert rule در این مخزن تعریف نشده، چون thresholdهای عملیاتی هنوز تصویب نشده‌اند. جزئیات و محدودیت‌ها در [آمادگی عملیات](docs/operations-readiness-fa.md) آمده است.

## شبیه‌ساز

`WaterMeterServer.FotaSimulator` ابزار CLI شبیه‌ساز terminal/FOTA است. سناریوها، گزینه‌ها و پیش‌نیازها در [راهنمای شبیه‌ساز](WaterMeterServer.FotaSimulator/README.md) آمده‌اند. آن را فقط به WorkerService و دیتابیس آزمایشی وصل کنید.

## اسناد اصلی

- [معماری جاری](docs/architecture-current-fa.md)
- [وضعیت پیاده‌سازی](docs/implementation-status-fa.md)
- [راهنمای توسعه محلی](docs/راهنمای-مهاجرت-و-بازیابی-سامانه.md)
- [آمادگی تحویل و عملیات](docs/operations-readiness-fa.md)
- [ماتریس قرارداد پروتکل](docs/protocol-contract-matrix-fa.md)
- [محیط آزمون Docker](docs/local-docker-test-fa.md)
