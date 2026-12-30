# مرحلة 4 — بحث ومقارنة موثقان (بوابة قبل الكود)

التاريخ: 2026-12-30. الأساس: `a536e10a8` (خطة Ultimate) فوق `ecf08f30f`.
النطاق: QR باركود (4.4)، فهرس فريد مطبّع للتسلسلي وحالاته (4.6)، تصنيع WIP (4.9/4.11).
قرار التنفيذ في هذه الدفعة: **QR كاملاً** لأنه أعلى مستقل يكتمل بجودة بلا هجرة
وبلا انتظار قرار ترقيم هجرة من المنسق؛ الفهرس المطبّع وWIP موثقان أدناه للخطوة التالية.

## مصادر

### Microsoft Dynamics
- GS1 bar codes and QR codes (Dynamics 365 Supply Chain):
  https://learn.microsoft.com/en-gb/dynamics365/supply-chain/warehousing/gs1-barcodes
  — GS1 في 1D (GS1-128) و2D (DataMatrix/QR)، معرّفات تطبيق AI: ‏01 GTIN،
  10 دفعة، 17 انتهاء؛ مسح واحد يستخرج كل الحقول.
- Print barcodes from production orders (Business Central):
  https://learn.microsoft.com/en-us/previous-versions/dynamics365/release-plan/2025wave1/smb/dynamics365-business-central/print-barcodes-production-orders
  — طباعة 1D و2D من أمر الإنتاج مع Lot/Serial/Package اختيارياً.
- Production order posting / WIP (Finance):
  https://learn.microsoft.com/en-us/dynamics365/finance/general-ledger/production-posting
  — استهلاك مواد/وقت يرحّل WIP، تقرير تام يخفّض WIP ويرفع تام، إنهاء الأمر
  يسوّي WIP فعلياً؛ WIP لكل أمر يجب أن يصفر عند الإغلاق.
- تصميم ملصقات مستودع D365 (قواعد عملية): قيمة مقروءة نصياً بجانب الرمز،
  منطقة هدوء حول الرمز، QR/DataMatrix لبيانات متعددة الحقول بمسح واحد:
  https://scanworkx.com/label-design/

### Odoo
- تتبع دفعات/تسلسلي: التسلسلي وحدة واحدة بالضبط وفريد، الدفعة كمية؛
  رفض تكرار التسلسلي لنفس المنتج؛ ملصقات GS1 DataMatrix اختيارية:
  https://octurasolutions.com/resources/odoo-19-lot-and-serial-number-tracking-full-traceability-from-receipt-to-customer
  https://www.symake.com/odoo/books/odoo-warehouse-guide/receive-by-scanning/scan-lots-serials

### ERPNext
- Serial No: حالة مشتقة من الحركات (Active/Inactive/Delivered/Consumed/Expired)،
  فقط Active يُسلَّم، إلغاء الحركة يعيد الحالة، ربط أصل/ضمان/أمر عمل:
  https://docs.frappe.io/erpnext/serial-no.html
- حجز مخزون تسلسلي/دفعات وحالاته (GitHub frappe/erpnext):
  https://github.com/frappe/erpnext/pull/55806
- إعدادات تصنيع: مستودع WIP افتراضي وتام وخردة، إنشاء تسلسلي/دفعة من أمر العمل:
  https://docs.frappe.io/erpnext/manufacturing-settings

### GS1 Digital Link
- بنية URI: ‏`/01/{GTIN-14}` ثم بترتيب ثابت `/22/` ثم `/10/` دفعة ثم `/21/`
  تسلسلي، و`?17=YYMMDD` انتهاء في الاستعلام؛ GTIN يُبطَّن أصفاراً لـ14 مع
  رقم تحقق Mod-10؛ ترميز نسبي لما عدا الحروف والأرقام و`-._`؛ منطقة هدوء
  QR أربع وحدات:
  https://dlcode.org/guides/what-is-gs1-digital-link
  https://2dtracker.com/codes/gs1-digital-link

### الأمين / فينكس (وظيفة فقط، لا نسخ شكل)
- الأمين: فرض تسلسلي عند الإدخال/الإخراج، استيراد جماعي، قارئ باركود،
  ربط تسلسلي بصنف/انتهاء/دفعة، تصميم لصاقات بحقول مادة:
  https://alameenksa.com/advanced-features-2/
  https://www.itechksa.com/article.php?id=9
- فينكس: توليد/إدخال تسلسلي مع منع التكرار وضبط حركة، باركود مولّد تلقائياً
  للجرد والاستلام والتسليم، دمج تسلسلي/وزن/سعر في باركود:
  https://phenixsystems.com/services/products/Inventory
  https://phenixsoft.com/en/service/inventory

### GitHub (بديل مكتبة)
- QRCoder (MIT، C# نقي، صفر تبعيات، ECC قابل للضبط):
  https://github.com/Shane32/QRCoder

## جدول بدائل QR

| بديل | مصدر | ميزة | قرار |
|---|---|---|---|
| حزمة NuGet ‏QRCoder | GitHub أعلاه | ناضجة، ECC/إصدارات كاملة | **مرفوض**: تبعية خارجية جديدة ضد غرض reduce (ملفات/بناء/بدء) وخطة 4.4 نصّت مرمّز offline byte/ECC M/v1-10؛ سطح الحزمة أوسع من الحاجة |
| مرمّز داخلي byte + ECI-UTF8، ECC M، إصدارات 1–10 | ISO/IEC 18004 عبر ممارسة Dynamics/GS1 أعلاه | صفر تبعية، يعمل offline، عربي UTF-8 صحيح، حجم محدود مفهوم | **مختار** |
| DataMatrix بدل QR | Odoo GS1 | أصغر | مرفوض الآن: الخطة سمّت QR وGS1 Digital Link، وكاميرات الهواتف تقرأ QR |
| نص ثابت فقط (الموجود) | — | موجود | يُحفظ كما هو؛ QR إضافة لا استبدال |

## قرارات ملزمة للتنفيذ

1. QR symbology رابعة في مصمم الملصق بجانب Code128/Code39/EAN13، تُحفظ في
   JSON التصميم القائم (لا هجرة قاعدة)، وتسري على المعاينة والطباعة
   (مصمم + طباعة باركود + توليد جماعي عبر نفس `BuildBarcode`).
2. مرمّز: byte mode، ECC M، أصغر إصدار 1–10 يتسع، ECI 26 عند غير ASCII
   (عربي)، رفض صريح عند تجاوز سعة v10-M بدل قصّ صامت، قناع بأقل عقوبة
   ISO، منطقة هدوء 4 وحدات على الأقل في الرسم، مربع دائماً.
3. متغير ملصق `GS1_LINK`: يبني Digital Link من باركود GTIN صالح
   (8/12/13/14 رقماً، تحقق Mod-10، تبطين لـ14) مع `/10/` و`/21/` و`?17=`
   عند توفرها؛ باركود غير GTIN يعطي فارغاً لا رابطاً مخترعاً، وعنصر
   GS1_LINK الفارغ يظهر «بيانات غير صالحة» لا باركوداً بديلاً صامتاً.
4. قواعد مان ثابتة: خدمية لا مخزون (لا مساس)، وحدات بمعادل (QR لكل
   مادة/وحدة عبر صف الطباعة القائم)، class منفصل عن itemsGroup (متغيراهما
   قائمان)، أربع لغات لمفتاح المتغير الجديد، أرقام غربية.

## ما لم يُنفذ هنا ولماذا (صريح)

- **فهرس فريد مطبّع للتسلسلي (4.6)**: الموجود `UNIQUE(company_id,item_id,serial_no)`
  دقيق في SQLite وPostgreSQL (`dba/mig/*/inv.sql`)، لكن `SN-1` و` sn-1 `
  متمايزان فيه. العلاج: هجرة جديدة برقم يخصصه المنسق (لا إعادة كتابة
  مطبقة) تضيف فهرساً فريداً على `(company_id,item_id,UPPER(TRIM(serial_no)))`
  بعد فحص مكررات مطبّعة يوقف الهجرة برسالة لا حذف صامت، مع تطبيع عند
  الكتابة في `BatchSerial`. لم تُبنَ هنا لتفادي تصادم ترقيم هجرات المراحل
  المتوازية.
- **حالات Reserved/InTransit/Used (4.6)**: ERPNext/Odoo يثبتان الحاجة، لكنها
  تمس مسارات حجز/تحويل/بيع متزامنة؛ تُبنى مع الفهرس المطبّع في دفعة واحدة
  مختبرة، لا نصف حالة.
- **WIP تصنيع/مشاريع (4.9/4.11)**: معيار Dynamics «WIP يصفر لكل أمر عند
  الإغلاق» هو القبول، ويحتاج بُعد مشروع في أسطر قيد (مرحلة 2/3)؛ بداية
  ناقصة الركائز مرفوضة بقاعدة «ما يكتمل لا ما يبدأ».
