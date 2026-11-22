# استقرار Water Meter Server روی Linux

## انتشار

روی سیستم توسعه:

```bash
dotnet publish WaterMeterServer.WorkerService/WorkerService.csproj \
  -c Release -r linux-x64 --self-contained false \
  -o .deploy/linux-publish
```

محتویات `.deploy/linux-publish` را در سرور به `/opt/water-meter-server` منتقل کنید.

## ساخت کاربر و نصب سرویس

```bash
sudo useradd --system --no-create-home --shell /usr/sbin/nologin watermeter
sudo mkdir -p /opt/water-meter-server
sudo chown -R watermeter:watermeter /opt/water-meter-server
sudo cp .deploy/water-meter-server.service /etc/systemd/system/water-meter-server.service
```

## تنظیم secrets

فایل `/etc/water-meter-server.env` را بسازید:

```ini
ConnectionStrings__DefaultConnection=Host=127.0.0.1;Port=5432;Database=watermeter;Username=postgres;Password=CHANGE_ME
Protocol__AesKey=CHANGE_ME_32_CHARACTER_AES_KEY
Api__ApiKey=CHANGE_ME_LONG_RANDOM_API_KEY
Api__Listen=http://127.0.0.1
Api__Port=5080
TcpServer__Port=502
```

سپس:

```bash
sudo chmod 600 /etc/water-meter-server.env
sudo chown root:root /etc/water-meter-server.env
```

## فعال‌سازی و بررسی

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now water-meter-server
sudo systemctl status water-meter-server
sudo journalctl -u water-meter-server -f
```

## تست API

```bash
curl -H "X-Api-Key: CHANGE_ME_LONG_RANDOM_API_KEY" \
  http://127.0.0.1:5080/api/meters
```

## Reverse proxy و HTTPS

API فقط روی loopback (`127.0.0.1:5080`) گوش می‌دهد و باید از Nginx روی همان میزبان در دسترس باشد. فایل نمونهٔ `.deploy/nginx/api.conf` را پس از جایگزینی `api.example.com` با دامنهٔ واقعی در `/etc/nginx/conf.d/water-meter-api.conf` نصب کنید. پیش از فعال‌سازی، گواهی معتبر را برای همان دامنه تهیه کنید؛ مسیر پیش‌فرض نمونه با Certbot/Let's Encrypt سازگار است.

`API_ALLOWED_ORIGINS` یا `Api__AllowedOrigins__0` را روی origin دقیق فرانت (شامل scheme و port) تنظیم کنید. CORS در خود API اعمال می‌شود؛ Nginx هدر CORS جداگانه اضافه نمی‌کند تا پاسخ تکراری ایجاد نشود.

پس از نصب و دریافت گواهی، پیکربندی را بررسی و Nginx را بارگذاری مجدد کنید:

```bash
sudo nginx -t
sudo systemctl reload nginx
curl -i https://api.example.com/api/v2/auth/me
```

فایروال عمومی فقط TCP `80/443` را برای وب باز کند. TCP کنتورها روی `502` سرویس جداگانه است و باید در فایروال/Security Group فقط از شبکه‌های واقعی و مجاز کنتورها پذیرفته شود؛ API روی `5080` نباید از بیرون قابل دسترسی باشد. مسیر سلامت داخلی را با `curl http://127.0.0.1:5080/readyz` بررسی کنید. پیش از انتشار اصلی، دامنه، گواهی، origin فرانت، شبکهٔ مجاز کنتورها و دستورهای rollback باید برای همان محیط تأیید و ثبت شوند.
