-- 175 - Align exact-time group promotion bounds across database providers.
-- Legacy rules receive explicit all-day bounds before the NOT NULL contract is applied.
UPDATE public.itm_grp_promo_rule
SET valid_from = CASE
        WHEN valid_from ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}$'
            THEN left(valid_from, 19)
        WHEN valid_from ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$'
            THEN valid_from || 'T00:00:00'
        ELSE '0001-01-01T00:00:00'
    END,
    valid_to = CASE
        WHEN valid_to ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}$'
            THEN left(valid_to, 19)
        WHEN valid_to ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$'
            THEN valid_to || 'T23:59:59'
        ELSE '9999-12-31T23:59:59'
    END;

UPDATE public.itm_grp_promo_rule
SET valid_to = '9999-12-31T23:59:59'
WHERE valid_to <= valid_from;

ALTER TABLE public.itm_grp_promo_rule
    ALTER COLUMN valid_from SET NOT NULL,
    ALTER COLUMN valid_to SET NOT NULL;

ALTER TABLE public.itm_grp_promo_rule
    ADD CONSTRAINT ck_itm_grp_promo_rule_exact_time_175
    CHECK (
        valid_from ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}$'
        AND valid_to ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}$'
        AND valid_to > valid_from
    );
