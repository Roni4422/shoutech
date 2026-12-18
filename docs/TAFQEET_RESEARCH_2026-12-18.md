# Tafqeet (amount in words) research — 2026-12-18

Sources consulted (functional rules only, no code copied):
- https://www.invoicora.com/ar/tafqeet/
- https://theomnikit.com/money/arabic-amount-in-words
- https://chequemaster.com/blog/kwd-bhd-omr-cheque-amount-in-words
- https://dev.to/sakeden12/converting-numbers-to-arabic-words-in-javascript-is-harder-than-you-think-2fkh

Rules adopted: 1/2 noun first (دينار واحد، ديناران); 3-10 opposite
gender + plural noun; 11-99 singular accusative; hundreds/
thousands/millions singular genitive; dual loses nun before the
noun (مائتا، ألفا، مليونا); فقط ... لا غير seals the amount.
Currency decimals: KWD/BHD/OMR/JOD = 1000 subunits (3 decimals,
fils/baisa), SAR/AED/QAR = 100 (2 decimals). Arabic tafqeet in
Arabic UI; English amount-in-words otherwise (Fr/Tr fall back to
English wording for now — named gap).
Page numbering: report pages already carried Page X / Y
(RptRend); central print preview now shows the footer number,
designer variables PageNumber/TotalPages added.
