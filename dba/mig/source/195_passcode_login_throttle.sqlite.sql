-- 195 - Persisted global throttle for password-only (hide-username)
-- sign-in: one row per company code. A passcode failure cannot be
-- attributed to one account, so the per-account lockout never engaged
-- on that path. Additive; absence of a row means no failures recorded.
CREATE TABLE IF NOT EXISTS passcode_login_throttle (
    company_code TEXT PRIMARY KEY,
    failed_count INTEGER NOT NULL DEFAULT 0,
    locked_until TEXT,
    updated_at TEXT
);
