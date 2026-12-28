# ماتریس ردیابی قرارداد پروتکل V0.3

**مرجع اصلی:** `Protocol Docs/Iranian Electromagnetic Water Meter Standard Communication Protocol_V0.3 (Public Version)-260803.docx`
**مرجع شناسه‌ها و Remote:** `Protocol Docs/Overseas water meter - Iranian electromagnetic water meter - Data IDV04_20260203.xlsx`
**قاعدهٔ تعارض:** سند Word بر Excel مقدم است. تصمیم‌های صریح نقشه‌راه برای پروژه پذیرفته‌اند و نباید به‌عنوان الزام متن پروتکل نقل شوند.

**کنترل نسخه:** فایل آرشیوی `docs/archive/protocol/Iranian Electromagnetic Water Meter Standard Communication Protocol_V0.3 (Public Version)-260416.docx` یک snapshot تاریخی و محتوای همسان با مرجع جاری نیست. مقایسهٔ مستقیم جدول‌ها نشان می‌دهد نسخهٔ جاری 260803 طول `70F2H` را از ۴۹ به ۵۰ و فیلد «مقدار باقی‌مانده» را از ۴ به ۵ بایت تغییر داده؛ مجوزهای `70F4H` و `70F5H` در نسخهٔ جاری از R به RW تغییر کرده‌اند، درحالی‌که Excel برای هر دو R می‌گوید. کد و این ماتریس باید به نسخهٔ جاری Word استناد کنند؛ اختلاف با Excel و vector قدیمی همچنان باز می‌ماند.

> شماره‌صفحه‌ها از فهرست سند Word گرفته شده‌اند. تبدیل دیداری DOCX در این محیط به‌علت خطای runtime در Snap LibreOffice انجام نشد؛ بنابراین تصویر صفحات بازبینی نشده است.

## قاب، نشست و رمزنگاری

| الزام | مرجع | قرارداد | وضعیت کد/آزمون |
|---|---|---|---|
| ترتیب بایت | §5.1، ص.۷ | در نبود تصریح خلاف، Big-endian | مسیرهای اصلی Big-endian هستند؛ تطبیق کامل payloadها ادامه دارد. |
| قاب انتقال | §5.1، جدول قاب، ص.۷ | `68 T V L(2) MID C D CRC(2) 16`؛ `L` طول کل قاب، `D=L-10` | `TryParse_RetainsIncompleteFrameUntilAllBytesArrive`, `TryParse_HandlesTwoCoalescedFramesOneAtATime` و `TryParse_SkipsNoiseBeforeHead` این حالت‌ها را unit-test می‌کنند؛ `TcpServer_HandlesFragmentedHandshakeAndCoalescedRetryOnSameConnection` قطعه‌بندی و write ترکیبی را روی socket واقعی می‌سنجد. همهٔ نوع‌های فریم هنوز در سطح socket آزموده نشده‌اند. |
| Control Domain بیرونی | §5.2، ص.۷ | `01` گزارش Terminal→Server، `02` توزیع Server→Terminal، `05` پایان نشست Server→Terminal | parser برای نوع فریم مقادیر مجاز را whitelist می‌کند؛ dispatcher ورودی کنتور با Control `02` یا `05` را با پاسخ رد می‌کند و MID/frame number ترمینال را ثبت یا state ارتباط را تغییر نمی‌دهد؛ آزمون `FrameDispatcher_RejectsServerToTerminalControlCodesFromMeter` این دو مقدار را پوشش می‌دهد. پوشش function code و پاسخ‌ها در ماتریس‌های مربوط آمده است. |
| MID | §5.1 جدول قاب، ص.۷؛ §3.4، ص.۴ | جدول قاب می‌گوید MID پایین‌رو با آخرین بالاروی برابر است و بعد از ارسال Terminal یک واحد زیاد می‌شود؛ §3.4 قاعدهٔ کلی «بزرگ‌تر از قبلی» را می‌دهد. | دو بیان سند کاملاً هم‌ارز نیستند. سیاست پروژه با انتخاب کاربر: فقط MID دقیقاً بعدیِ بالاروی پذیرفته شود؛ پاسخ سرور MID همان فریم ورودی را بازتاب دهد. آزمون `FrameDispatcher_RejectsTransportFrameWithRegressedMidOrFrameNumber` رد MID عقب‌رفته/جهشی و MID پاسخ را می‌سنجد. |
| REQID | §7.1.1، جدول Data Field، ص.۸ | فیلد دو‌بایتی؛ پاسخ همان REQID درخواست را برمی‌گرداند. با MID یکی نیست. | تطبیق پاسخ با دستگاه، نشست، function و REQID آزمون جامع ندارد. |
| شمارهٔ فریم نشست | §3.3–3.4، ص.۴ | در نشست جدید شمارنده‌ها از نو شروع می‌شوند؛ سیستم از ۰ و Terminal از مقدار بالاتر؛ rollback نامعتبر است. | `ConnectionContext` rollback را رد می‌کند؛ reset همهٔ stateها و رفتار جهش آزمون شود. |
| Handshake | §6.1–6.2، صص.۷–۸؛ جداول handshake؛ B.1، ص.۲۰ | درخواست `T=05/C=01`؛ پاسخ `T=05/C=02`؛ نتیجه دو‌بایتی و Session ID چهار‌بایتی تولیدشده توسط Master Station. پیشنهاد سند برای SID: ۹ رقم انتهایی meter به BCD و سپس HEX. | vectorهای رسمی درخواست/پاسخ در تست، frame/CRC و کل plaintext رمزگشایی‌شده را assert می‌کنند؛ رشتهٔ plaintext چاپی Word با ciphertext در چند بایت صفر اختلاف دارد. قرارداد پروژه می‌گوید سرور SID را تولید و نگهداری کند. |
| AES و padding | §3.5.1–3.5.2، صص.۴–۵ | AES-128-ECB و PKCS#7 با بلوک ۱۶‌بایتی؛ XOR با `A5` محلی است؛ دادهٔ راه دور مستقیم رمز می‌شود. | `AesCryptoService` هست؛ تست مستقل padding/کلید نامعتبر و تمام vectorهای مرجع لازم است. |
| کلید | §3.5.3–3.5.4، ص.۵؛ Excel، `Simple Data Objects`، ردیف ۲۱ | Word می‌گوید کلید جدید راه دور را سیستم می‌فرستد و پس از پاسخ، تعامل‌های بعدی با کلید جدیدند؛ Word شناسهٔ `0067H` را در این بند نام نمی‌برد. Excel، `0067H` را Remote communication key، ASCII شانزده‌بایتی و Remote=√ معرفی می‌کند. | رابطهٔ دقیق `0067H` با کلید AES فعال از Word اثبات قطعی ندارد. سیاست محافظه‌کارانه: بدون مرجع صریح، `0067H` را به کلید فعال AES وصل نکنیم. |
| CRC | ضمیمهٔ C، ص.۲۰؛ محدوده در §5.1 | CRC-16، آغاز `0x0000`، چندجمله‌ای `0x1021`، MSB-first و بدون reflection در قطعه‌کد؛ محدوده از MID تا D است. | `Crc16` هست؛ fixture مستقل CRC لازم است. ترتیب بایت CRC باید با vector سیمی تثبیت شود. |

## نقشهٔ payload شناسهٔ `70F2H`

ضمیمهٔ A.1، جدول ۲۶، ص.۱۶، طول payload را ۵۰ بایت می‌گوید. offsetها از صفر و نسبت به ابتدای payload پس از `ID(2)+Length(1)` هستند.

| offset | طول | فیلد | signedness/encoding | واحد یا قاعده | وضعیت فعلی |
|---:|---:|---|---|---|---|
| 0 | 6 | ساعت Terminal | BCD، `YYMMDDhhmmss` | زمان | خوانده می‌شود |
| 6 | 2 | ولتاژ اصلی | unsigned 16-bit، BE | 0.001 V | خوانده می‌شود |
| 8 | 2 | ولتاژ پشتیبان | unsigned 16-bit، BE | 0.001 V | خوانده می‌شود |
| 10 | 1 | CSQ-GPRS | یک بایت؛ signedness/range در مرجع مشخص نشده | طبق تعریف مودم | خوانده می‌شود |
| 11 | 5 | تجمعی مثبت | unsigned 40-bit، BE | 10 L | خوانده می‌شود |
| 16 | 5 | تجمعی معکوس | unsigned 40-bit، BE | 10 L | خوانده می‌شود |
| 21 | 3 | دبی لحظه‌ای | signed 24-bit، BE | 10 L/h | خوانده می‌شود |
| 24 | 5 | حجم مجاز دورهٔ جاری | unsigned 40-bit، BE | 10 L؛ مدل و API به لیتر تبدیل می‌کنند | `CurrentPeriodAllowedVolumeLiters`؛ مستقل از `RemainingAllowance` در آفست ۳۳ است. |
| 29 | 4 | زمان کارکرد پمپ | unsigned 32-bit، BE | ساعت | offset اصلاح شد. |
| 33 | 5 | سهمیهٔ باقی‌ماندهٔ دوره | unsigned 40-bit، BE | 10 L | offset اصلاح شد. |
| 38 | 5 | مصرف اضافی دوره | unsigned 40-bit، BE | 10 L | offset اصلاح شد. |
| 43 | 3 | بیشینهٔ دبی روزانه | signed 24-bit؛ signed بودن در Excel تأیید می‌شود | 10 L/h | offset اصلاح شد. |
| 46 | 4 | میانگین دبی روزانه | unsigned 32-bit، BE | L/h؛ مثال ۱۶۰۰ یعنی ۱۶٫۰۰ | offset اصلاح شد. |
|  | **۵۰** | **جمع طول اجزا** |  |  | **قرارداد پذیرفته‌شدهٔ نقشه‌راه: ۵۰ بایت.** |

### ناسازگاری طول `70F2H`

- Word، ضمیمهٔ A.1، جدول ۲۶، ص.۱۶: طول ۵۰ درج شده و جمع اجزای شرح‌داده‌شده هم ۵۰ است.
- Excel، برگهٔ `Dataset ID`، ردیف ۱۲: ستون `length` مقدار ۴۹ دارد.
- Word، ضمیمهٔ A.1، همان جدول: فیلد مقدار باقی‌مانده را ۵ بایت و واحد را 10 L شرح می‌دهد؛ Excel، `Dataset ID`، ردیف‌های ۱۹–۲۰، زیرشناسهٔ `0027H` را ۴ بایت و L ثبت می‌کند.
- snapshot آرشیوی Word با پسوند `260416` نیز در جدول ۲۶، `70F2H` را ۴۹ بایت و همین فیلد را ۴ بایت ثبت کرده است؛ Word جاری با پسوند `260803` این دو مورد را به ۵۰ و ۵ تغییر می‌دهد. این تاریخچه نشان می‌دهد اختلاف Excel/vector ممکن است از نسخهٔ قدیمی قرارداد ناشی شده باشد، اما به‌تنهایی صحت vector قدیمی را تعیین نمی‌کند.
- Word، ضمیمهٔ B.2.1.1، ص.۲۰: byte طول `70F2H` را `31H` (۴۹) نشان می‌دهد؛ در مرزبندی متن استخراج‌شده، شناسهٔ شیء بعدی با آن طول هم‌تراز نیست.
- نقشه‌راه صریحاً ۵۰ را برای نسخهٔ پروژه پذیرفته است. parser و fixture مستقل اکنون ۵۰ را الزام می‌کنند؛ ناسازگاری Excel/vector ثبت می‌ماند. تست `FrameParser_ParsesOfficialPeriodicReportingFirstFrameVector` تمام plaintext حاصل از ciphertext ضمیمهٔ B.2.1 را byte-for-byte assert می‌کند. رشتهٔ `Data Domain Decryption` چاپ‌شده در Word با plaintext رمزگشایی‌شده از ciphertext در چند بایت صفر اختلاف دارد؛ تا اصلاح مرجع، آزمون ciphertext+CRC+AES را قطعی می‌گیرد و اختلاف متن چاپی را آشکار نگه می‌دارد. بردار ciphertext همچنین `70F2H` را با طول `31H` (۴۹) نشان می‌دهد؛ تست مستقل offsetهای قرارداد ۵۰‌بایتی را جدا می‌سنجد.

## اشیای دوره‌ای و رکوردها

| شناسه | مرجع | طول payload | قالب | Remote در Excel | وضعیت کد |
|---|---|---:|---|---|---|
| `B064H` | Word A.1 ص.۱۶؛ Excel `Dataset ID` ردیف ۱۱ | 6 | آخرین ۶ بایت شمارهٔ کنتور، BCD | بله | `MeterIdentificationPayloadParser.ParseB064` طول دقیق و BCD را اعتبارسنجی و ۱۲ رقم را برمی‌گرداند؛ dispatcher آن را پیش از ACK در spool بادوام می‌گذارد و worker با `ReportId` در `alarm_status_logs` از نوع `IdentificationReport` ثبت می‌کند. آزمون PostgreSQL replay همان MID و ثبت جداگانهٔ MIDهای متفاوت را پوشش می‌دهد. این مقدار برای تطبیق هویت handshake استفاده نمی‌شود، چون رابطهٔ آن‌ها از مرجع قطعی نشده است. |
| `B05CH` | Word A.1 ص.۱۶؛ Excel `Dataset ID` ردیف ۲۵ | 10 | دو unsigned پنج‌بایتی، مثبت/معکوس، واحد 10 L | بله | `DailyFrozenPayloadParser.ParseB05C` دو مقدار ۴۰بیتی را با طول دقیق parse می‌کند؛ آزمون ترتیب بایت و طول افزوده شد. |
| `B070H` | Word A.1 ص.۱۶؛ Excel `Dataset ID` ردیف ۲۷ | 3 | سه بایت status/bit flags؛ بعضی بیت‌ها reserved | بله | `AlarmStatusPayloadParser.ParseB070` بیت‌های مصرف‌شده را مستقل map می‌کند و dispatcher از آن استفاده می‌کند؛ آزمون هر ۱۵ flag و طول افزوده شد. |
| `70EEH` | Word A.1 ص.۱۶؛ Excel `Dataset ID` ردیف ۲۸ | 90 | ۱۰ رکورد × ۹ بایت؛ زمان BCD شش‌بایتی + کد رخداد دو‌بایتی + زیرکد یک‌بایتی | بله | `TerminalEventParser.Parse70EE` هر ۱۰ رکورد را مستقل parse و BCD نامعتبر را رد می‌کند؛ آزمون طول و تمام رکوردها افزوده شد. |
| `B06BH` | Word A.4 جدول ۲۸ ص.۱۹؛ Excel `Record` ردیف ۶۰ | **25، طبق جمع فیلدها و نقشه‌راه** | زمان BCD پنج‌بایتی + تجمعی مثبت ۸ + تجمعی معکوس ۸ + دبی signed سه‌بایتی + رزرو ۱ | بله | parser مستقل ۲۵‌بایتی و تست offset/signedness اضافه شد. خانهٔ طول Word به صورت `1 7` استخراج می‌شود؛ اجزا جمعاً ۲۵ هستند. |
| `B033H` | Word A.4 جدول ۲۸ ص.۱۹؛ Excel `Record` ردیف ۶۵ | 250 | `YYMM` دو‌بایتی BCD + ۳۱ تجمعی unsigned هشت‌بایتی، واحد L، هرکدام مقدار پایان روز ۲۴:۰۰؛ نبود داده با صفر پر می‌شود | بله | `ParseB033` BCD سال/ماه را validate و ۳۱ مقدار BE را decode می‌کند؛ پاسخ `07H/08H` نیز parser را اجرا می‌کند. سیاست پیاده‌سازی سال `2000+YY` است؛ `RecordTime` ابتدای ماه را نشان می‌دهد و payload خام حفظ می‌شود. |
| `B034H` | Word A.4 جدول ۲۸ ص.۱۹؛ Excel `Record` ردیف ۶۷ | 250 | `YYMM` دو‌بایتی BCD + ۳۱ تجمعی معکوس unsigned هشت‌بایتی، واحد L؛ نبود داده با صفر پر می‌شود | بله | `ParseB034` BCD سال/ماه را validate و ۳۱ مقدار BE را decode می‌کند؛ پاسخ `07H/08H` نیز parser را اجرا می‌کند. سیاست پیاده‌سازی سال `2000+YY` است؛ `RecordTime` ابتدای ماه را نشان می‌دهد و payload خام حفظ می‌شود. |
| `B035H` | Word A.4 جدول ۲۸ ص.۱۹؛ Excel `Record` ردیف ۶۹ | 97 | `YY` یک‌بایتی BCD + ۱۲ تجمعی مثبت unsigned هشت‌بایتی، واحد L، مقدار پایان هر ماه؛ نبود داده با صفر پر می‌شود | بله | `ParseB035` سال BCD و ۱۲ مقدار BE را decode و در پاسخ رکورد validate می‌کند. سیاست پیاده‌سازی سال `2000+YY` است؛ `RecordTime` ابتدای سال را نشان می‌دهد و payload خام حفظ می‌شود. |
| `B036H` | Word A.4 جدول ۲۸ ص.۱۹؛ Excel `Record` ردیف ۷۱ | 97 | `YY` یک‌بایتی BCD + ۱۲ تجمعی معکوس unsigned هشت‌بایتی، واحد L؛ نبود داده با صفر پر می‌شود | بله | `ParseB036` سال BCD و ۱۲ مقدار BE را decode و در پاسخ رکورد validate می‌کند. سیاست پیاده‌سازی سال `2000+YY` است؛ `RecordTime` ابتدای سال را نشان می‌دهد و payload خام حفظ می‌شود. |

## اشیای read/write مهم

| شناسه | Word A.3، ص.۱۷ | طول | Excel/Remote | مورد پیگیری |
|---|---|---:|---|---|
| `0002H` | ساعت، RW، BCD | 6 | Simple Data Objects | codec زمان و range |
| `0067H` | کلید مشتری، W | 16 | Remote=√؛ Excel مجوز RW می‌زند | اختلاف مجوز؛ رابطه با AES نامعلوم؛ API فعلی write-only است. |
| `70B6H` | ماسک رفتار شیر/پمپ، RW | 2 | Remote=√ | محدودهٔ bitها و reservedها آزمون شود. |
| `70F4H` | شروع/پایان چهار دوره، RW | 24 در Word | Composite: Remote=√، صفت R | اختلاف RW در Word با R در Excel؛ API نوع composite و مجوز را اعتبارسنجی کند. |
| `70F5H` | آب مجاز چهار دوره، RW | 20 در Word | Composite: Remote=√، صفت R | اختلاف RW/R؛ چهار مقدار unsigned پنج‌بایتی. |
| `B055H` | فاصلهٔ freeze، RW؛ ۳۰/۶۰/۹۰/۱۲۰ | 1 | Simple Data Objects | enum/range باید enforce شود. |
| `B061H` | بارگذاری پرتواتر، RW | 3 | Simple Data Objects | یک بایت interval مجاز + دو بایت BCD ساعت/دقیقه. |
| `70C0H` | DST، RW | 7 | Simple Data Objects | ۳+۳ بایت BCD و adjustment در بازهٔ −۱۲ تا +۱۲، واحد ۱۰ دقیقه. |
| `70DAH` | کنترل پمپ، RW | 1 | Remote=√ | مقادیر دقیقاً ۰، ۱، ۲؛ `RemoteDataObjectRules` اعتبارسنجی یک‌بایتی مشترک دارد و API آن را حتی برای payload Base64 اعمال می‌کند؛ آزمون ۰/۱/۲ و مقادیر خارج دامنه افزوده شد. |
| `200EH` | ضریب جابه‌جایی پیک، RW | 2 | Simple Data Objects | بازهٔ ۰ تا ۱۰. |
| `0016H` / `A013H` / `200AH` | IMEI / IMSI / ICCID، R | 15 / 15 / 20 | Simple Data Objects | ASCII با طول ثابت. |
| `2012H` | APN، RW | 32 | Simple Data Objects | ASCII؛ padding و محدودیت طول بررسی شود. |
| `2007H` | IPv4 شانزده‌بایتی + port unsigned دوبایتی | 18 | Simple Data Objects | payload مرکب با validation جدا لازم است. |

## FOTA و Remote IDهای مرجع

| شناسه | Excel | شرح موجود | وضعیت |
|---|---|---|---|
| `4304H` | `Firmware upgrade`، Remote=√ | وضعیت upgrade؛ payload چهار‌بایتی با status، علت خطای download و reservedها | Word Appendix B.4 vector دارد؛ assertionهای فعلی محدودند. |
| `4305H` | Remote=√ | اطلاعات firmware؛ version چهار‌بایتی BCD، size چهار‌بایتی، CRC32 چهار‌بایتی | Word Appendix B.4 vector دارد. |
| `4306H` | Remote=√ | پارامتر segment؛ درخواست terminal برای offset/length | قالب در vector هست؛ bounds و آخرین segment آزمون شود. |
| `4307H` | Remote=√ | payload firmware شامل offset/length/data/CRC | طول متغیر؛ سقف و CRC آزمون شود. |
| `430CH` | Remote=√ | درخواست upgrade؛ یک‌بایتی، ۰ عدم upgrade و ۱ تأیید | Word Appendix B.4 vector دارد. |
| `430EH` | Excel Remote=√ | پاسخ دریافت وضعیت upgrade | در Word مرجع V0.3 تأیید نشد؛ فعلاً خارج از contract نسخهٔ اول. |

Excel در برگه‌های `Simple Data Objects` و `Composite data objects` شناسه‌های Remote دیگری هم علامت زده است، از جمله `0067H`, `70B6H`, `70DAH`, `70F4H`, `70F5H` و چندین شناسهٔ دیگر. بنابراین `RemoteDataObjectCatalog.Current` با ۹ مدخل گزارش/FOTA، فهرست exhaustive همهٔ شناسه‌های قابل‌دسترسی راه دور نیست؛ هدف آن باید در مرحلهٔ API/catalog جدا و روشن شود.

## Function code، پاسخ و ابهام‌ها

| موضوع | مرجع | رفتار مستند | سیاست/آزمون لازم |
|---|---|---|---|
| گزارش `01H` | §7.1.1 و §7.2 صص.۸–۹؛ B.2.1 ص.۲۰ | تعداد اشیا یک‌بایتی؛ هر شیء ID دوبایتی، length یک‌بایتی و محتوا. پاسخ سرور تابع resume flag است. | plaintext نمونهٔ B.2.1 دقیقاً assert می‌شود؛ parse معنایی و offset/طول 70F2 در آن نمونه با قرارداد ۵۰‌بایتی ناسازگار است و جداگانه آزموده می‌شود. |
| خواندن `04H` | §7.1.1.4 و §7.5 صص.۸،۱۰ | برای ID ناشناخته، یک بند count=`0` و بند دیگر count=`FFH` می‌گوید. | تعارض داخلی Word حل‌نشده است. dispatcher هر دو marker را رد فرمان می‌شمارد؛ simulator و E2E فعلی marker `FFH` را می‌آزمایند و builder فعلی نیز همان را می‌فرستد. marker canonical هنوز تصمیم پروتکلی نهایی نشده است. |
| نوشتن `05H` | §7.1.1.5 و §7.6 صص.۸،۱۱ | ID ناشناخته در دو بند count=`0`/`FFH`؛ readonly/restricted result=`2`؛ خارج از range result=`1`. | پاسخ‌های object-level موفقیت `0`، خارج از بازه `1` و محدودیت دسترسی `2` در `Write_response_maps_documented_terminal_result_to_command_status` با PostgreSQL آزموده می‌شوند؛ marker پاسخ ID ناشناخته به‌علت تعارض داخلی Word باز است. |
| رکورد از زمان `07H` | §7.1.1.6 و §7.7 صص.۸،۱۳؛ A.4 ص.۱۹ | unknown ID در یک بند تکرار بستهٔ قبلی و در بند دیگر همان ID/count=`FFH` می‌گیرد. اگر سقف رکورد پر شود، ادامه در صورت توافق مجاز است ولی قالب صفحهٔ بعد تعریف روشن ندارد. | ابهام ادامه و unknown باز؛ قالب نباید حدس زده شود. |
| رکورد اخیر `08H` | §7.1.1.7 و بخش مربوط در بدنه | سقف ارتباط و resume کلی ذکر می‌شود؛ رفتار unknown در متن‌های مرتبط یکسان نیست؛ شمارهٔ صفحه از DOCX در این runtime تأیید دیداری نشد. | با فرمان‌های دیگر batch نشود؛ تا روشن‌شدن قالب، مستقل ارسال شود. |
| retry گزارش کنتور | Word جاری §4.2 و §7.2؛ B.2.1 | کنتور پس از ۳۰ ثانیه بی‌پاسخی گزارش را تا ۳ بار دوباره می‌فرستد | این تایمر/شمارنده رفتار ترمینال است؛ سرور آن را سیاست retry خودش فرض نمی‌کند. پاسخ ادامه/پایان پس از enqueue بادوام دادهٔ همان فریم صادر می‌شود. |

## کد و آزمون موجود

| نیازمندی | کد | آزمون | شکاف |
|---|---|---|---|
| Handshake و SID فعال | `FrameParser`, Singleton `SessionManager`, `FrameDispatcher`, `ConnectionContext`, `TcpServer` | vectorهای handshake؛ آزمون قفل per-meter، هم‌زمانی SID، reset state، SID قدیمی، duplicate و MID/frame number نامعتبر؛ socket واقعی برای handshake معتبر/ردشده، جایگزینی، هم‌زمانی/تکرار و قطع وسط فریم | SID مرکزی بررسی می‌شود؛ handshake جدید اتصال قبلی را cancel می‌کند و تکرار روی همان connection همان SID را پاسخ می‌دهد؛ taskها track می‌شوند. backpressure حجمی هنوز زیر بار اندازه‌گیری نشده است. |
| ورودی TCP و سقف فریم | `FrameParser.MaximumFrameLength`, `TcpServer` | رد طول اعلامی بالاتر از حد، coalesced frame، سقف اتصال، idle timeout و رد سقف بافر ناکافی | سقف فریم، اندازهٔ chunk، `MaxBufferedBytes` (pause/resume threshold)، تعداد اتصال و idle timeout تنظیم‌پذیرند؛ مقدار buffer برای یک فریم حداکثری به‌علاوهٔ یک chunk اعتبارسنجی می‌شود. تست بار برای مشاهدهٔ pause/resume هنوز لازم است. |
| گزارش رسمی | `FrameParser`, `FrameDispatcher` | `FrameParser_ParsesOfficialPeriodicReportingFirstFrameVector` | قاب، metadata و تمام plaintext رمزگشایی‌شده از ciphertext رسمی byte-for-byte بررسی می‌شوند؛ رشتهٔ plaintext چاپی Word با ciphertext در بایت‌های صفر ناسازگار است و طول 49 در vector با قرارداد 50 تفاوت دارد. |
| درخواست/پاسخ رسمی read | `FrameParser` | `FrameParser_ParsesOfficialTimeReadRequestVector`, `FrameParser_ParsesOfficialTimeReadResponseVector` | دو بردار B.2.2.1/.2، frame/CRC، SID، frame number و کل plaintext را بررسی می‌کنند؛ پاسخ‌های read منفی/نامعتبر در ماتریس مستقل Function Code ادامه دارند. |
| هویت و replay گزارش بادوام | `ReportIdentity`, `FrameDispatcher`, `DurableTelemetryReportProcessor` | آزمون‌های dispatcher و spool | dedupe نشست با کلید دستگاه+شیء+payload است؛ retry همان گزارش با MID دیگر در همان نشست دوباره enqueue نمی‌شود. نشست تازه کلیدهای قبلی را پاک می‌کند و رفتار بین‌نشستی عمداً تغییر نکرده است. |
| نقشهٔ دو نسخه‌ای 70F2 | `TelemetryParser.Parse70F2` | تست‌های map ۴۹/۵۰ بایتی و dispatcher | قالب ۵۰‌بایتی 260803 آفست ۲۴ پنج‌بایتی را به `CurrentPeriodAllowedVolumeLiters` نگاشت می‌کند. قالب ۴۹‌بایتی 260416 آفست ۲۴ چهار‌بایتی را به `RemainingAmount` نگاشت می‌کند و `CurrentPeriodAllowedVolumeLiters` را null می‌گذارد؛ فیلدهای بعدی یک بایت جابه‌جا هستند. capture رمزگشایی‌شده با CRC معتبر، payload واقعی ۴۹‌بایتی را تأیید کرد. |
| رکوردهای B06B و B033-B036 | `RecordPayloadParser`, `RecordResponseParser`, Dispatcher | `ParseB06B`, `ParseDailyPeriodRecord_*`, `ParseMonthlyPeriodRecord_*`, `ParseRecordResponse_*`, `DispatcherStoresValidPeriodRecordsAndCompletesRecordCommand` | طول/BCD/مقادیر BE/واحد L آزموده و payload خام در PostgreSQL حفظ می‌شود؛ RecordTime دوره را با تاریخ آغاز ماه/سال نشان می‌دهد. offset پاسخ 07H/08H برابر ID=11، count=13 و داده=14 است؛ قالب continuation همچنان مبهم است. |
| AES/CRC/FOTA | `AesCryptoService`, `Crc16`, builder/parser | vectorهای FOTA در `FotaProtocolTests`; `FrameDispatcher_RejectsServerToTerminalControlCodesFromMeter` | CRC مستقل، خطای padding و رد Control `02`/`05` در ورودی کنتور پوشش دارند؛ vector کامل مستقل read/write و پوشش کامل پاسخ‌های Function Code هنوز کم است. |
| کاتالوگ فرمان | `SmartCommandEndpoints.Objects`, `RemoteDataObjectRules` | آزمون‌های `RemoteDataObjectRules_AcceptsAllDocumented70DAValues` و رد payload/مقادیر نامعتبر | 70DA از نظر طول و enum اعتبارسنجی می‌شود؛ پوشش کامل catalog و مجوزهای `0067H`/`70F4H`/`70F5H` هنوز لازم و اختلاف سند/Excel باز است. |

## یافته‌های 260803: اختلاف اثبات‌شده و سؤال سازنده

### اختلاف اثبات‌شده

- سند جاری `Protocol Docs/Iranian Electromagnetic Water Meter Standard Communication Protocol_V0.3 (Public Version)-260803.docx`، پیوست A.1، جدول ۲۶، ص.۱۶، 70F2 را ۵۰ بایت می‌داند. آفست ۲۴ پنج‌بایتی و واحد آن ۱۰ لیتر است؛ مجموع فیلدها نیز ۵۰ می‌شود.
- آرشیو `docs/archive/protocol/Iranian Electromagnetic Water Meter Standard Communication Protocol_V0.3 (Public Version)-260416.docx`، پیوست A.1، جدول ۲۶، ص.۱۶، طول ۴۹ و فیلد آفست ۲۴ چهار بایتی دارد. capture رمزگشایی‌شده با CRC معتبر نیز همین قالب ۴۹‌بایتی را نشان می‌دهد.
- Excel `Protocol Docs/Overseas water meter - Iranian electromagnetic water meter - Data IDV04_20260203.xlsx`، برگهٔ `Dataset ID`، ردیف ۱۲ طول ۴۹ را نشان می‌دهد و ردیف‌های ۱۹–۲۰ برای زیرشناسهٔ 0027H طول ۴ بایت/واحد L ثبت می‌کنند؛ با Word جاری تعارض دارد.
- Word جاری، پیوست B.2.1.1، ص.۲۰، نمونهٔ فریم طول 70F2 را `31H` (۴۹) می‌نویسد، در حالی‌که A.1 همان نسخه ۵۰ می‌گوید. این تعارض داخل نسخهٔ جاری اثبات‌شده است؛ نمونه به‌تنهایی پشتیبانی firmware از ۴۹ را ثابت نمی‌کند.
- جدول A.1 جاری برای آفست ۲۴ ردپای ویرایشیِ «مقدار باقی‌مانده (remaining recharge amount)» و «حجم مجاز دورهٔ جاری» را کنار هم دارد و برای مقدار مجاز واحد ۱۰ لیتر می‌دهد. کد مقدار دوره را با نام و واحد مستقل نگه می‌دارد و `RemainingAllowance` آفست ۳۳ را جدا می‌کند.
- Word جاری §4.2، §7.2 و نمونه‌های B.2.1.1/B.2.1.2 retry را رفتار کنتور می‌داند: انتظار ۳۰ ثانیه و حداکثر سه ارسال مجدد. متن، سیاست retry سرور را تعریف نمی‌کند. §7.2 پاسخ ادامه را از پایان گزارش بر اساس resume flag جدا می‌کند و فرمان‌های سرور را پس از پایان گزارش مجاز می‌داند.

### سؤال سازنده

- نسخهٔ firmware در capture ارائه‌شده payload ۴۹‌بایتی فرستاده است؛ فریم CRC معتبر داشت و چهار شیء `B064(6)`, `70F2(49)`, `B05C(10)`, `70EE(90)` رمزگشایی شد. هر دو نقشهٔ مستند 260416 و 260803 بر اساس طول شیء پشتیبانی می‌شوند. قالب ۴۹‌بایتی فیلد حجم مجاز دورهٔ جاری نسخهٔ 260803 را ندارد.
- چرا نمونهٔ B.2.1.1 نسخهٔ 260803 هنوز length=`31H` دارد، در حالی‌که جدول همان نسخه طول ۵۰ را اعلام می‌کند؟ پاسخ firmware از متن فعلی اثبات‌پذیر نیست.

## گام‌های اجرایی بعد از ثبت ماتریس

1. تست مستقل `70F2H`، `B06BH`، framing، CRC و padding اضافه و اجرا شد.
2. parser/report dispatch `70F2H` روی payload دقیق ۵۰‌بایتی اصلاح شد؛ اختلاف ۴۹‌بایتی Excel/vector مستند باقی است.
3. پاسخ `07H/08H` از count عمومی جدا شد و offsetهای ID/count/records اصلاح شدند؛ payload رکورد با طول غیرمنتظره رد می‌شود.
4. ادامهٔ page/resume، پاسخ unknown-ID، offset/signedness سایر objectها و همهٔ vectorهای read/write هنوز باز است؛ پس مرحلهٔ ۲ کامل نیست.
