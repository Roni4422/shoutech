# قبول دورة: HR ورواتب (C10، بند 7.10)

> أساس: خطة Ultimate `a536e10a8` فوق تطوير `ecf08f30f`، بحث `docs/ULTIMATE_S7_RESEARCH.md` قبل أي كود. حالة صادقة: لا إغلاق بادعاء؛ CI/دفع/بناء ليست إغلاقاً. إثبات كل بند بدليله (أرقام متوقعة/فعلي، محركان، ويندوز مان أو خارجي حيث يسمى).

## النطاق

عقد→حضور/وردية/إجازة/قرض→رواتب→دفع/قيد→نهاية خدمة→تقارير. ساعة/بصمة وصلاحيات حقلية ضمن P1.

## الحالة الصادقة

HR إثبات مدين وبصمة/ساعة فجوة؛ P1 HR أعمق (عقود/ورديات/أجهزة/إجازة ساعية/أنظمة) في سجل Phenix. لا سيناريو HR في CycMx.

## معايير القبول

- [ ] حضور/إجازة/قرض يغذون راتباً واحداً بلا إدخال مكرر، ودفع يطابق مستحقاً
- [ ] قيد رواتب متوازن وذمة موظف وقرض بعد كل خطوة، نهاية خدمة تسوّي قرضاً وإجازة
- [ ] بيانات حساسة بصلاحية حقل، وبصمة جهاز حقيقي حيث تُدّعى

## سيناريو أرقام متوقعة (متوقع قبل تنفيذ، فعلي عند إثبات)

راتب 1000 وإضافي 100 وخصم غياب 50 واسترداد قرض 25: صافي 1025 ومستحق رواتب 1025 وقرض ينقص 25. دفع 1025: مستحق صفر. نهاية خدمة بمستحق 2000 وقرض متبقٍ 75: صافٍ مدفوع 1925.

## إثبات

اختبار آلي بأرقام متوقعة/فعلي على SQLite ثم PostgreSQL، وبناء 0/0 وCI تطوير، وويندوز مان للواجهة/الطباعة/الجهاز. عقد الترابط في بحث S7 يطبق كاملاً.


## 2026-12-31 — Leave carry-forward + cross-year split (gap agent 5/10)
Research/comparison first: Dynamics 365 HR leave plans accrue by frequency with seniority tiers, maximum carry-over and hour/day units (https://learn.microsoft.com/en-us/dynamics365/human-resources/hr-leave-and-absence-plans , https://learn.microsoft.com/en-us/dynamics365/human-resources/hr-leave-and-absence-parameters); Frappe HR/ERPNext leave types carry forward, earned leave accrues monthly, shifts carry grace/half-day thresholds and checkins feed attendance (https://asaanflows.com/blog/erpnext-payroll-hr-setup-guide). ShouTech already stored IsCarryForward/MaxCarryForward but never applied them, and a leave crossing 31 Dec deducted entirely from the start year. Fixed internally: allocation adds prior-year unused balance capped at MaxCarryForward (>0; 0 = uncapped), idempotent on re-allocation; approval/cancel split days by calendar year (HrLeaveApplication.DaysByYear) with per-year balance checks. Test Leave_CarryForwardCapped_CrossYearSplit_CancelRestores: 30-5=25 unused, carry capped 10, next year 40; cross-year 2+2 deducts 23/38, cancel restores 25/40. Remaining HR gaps: hourly leave, seniority-tier accrual ledger, biometric device import, non-monthly payroll, field permissions, Windows/live-PG proof.
