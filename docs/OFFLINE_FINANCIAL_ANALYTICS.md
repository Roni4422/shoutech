# Offline Financial Analytics Architecture

## Operating guarantee

Financial analysis is a native ShouTech capability. It must work with the company database selected at login (SQLite or PostgreSQL) and must not require internet access, a Microsoft account, a Power BI workspace, an embed token, or a cloud service.

The native analytics path is authoritative. It owns the calculations, report filters, saved metric definitions, chart data, drill-through navigation, and company-specific preferences. It must remain fully usable when the network adapter is disconnected.

## Native execution path

1. Read financial facts through the existing company-scoped reporting repositories and report queries.
2. Aggregate values locally for the selected company, fiscal period, branch, cost center, and other authorized dimensions.
3. Evaluate user-defined metric formulas with the in-process `FinMetricEngine`. The expression language is intentionally limited to decimal arithmetic, parentheses, unary signs, and named inputs. It does not execute SQL, scripts, reflection, dynamic compilation, or application code.
4. Render native WPF dashboards and charts. Chart selection must drill into the corresponding ShouTech report or originating document using existing permission checks.
5. Save user metrics, dashboard layouts, and preferences in the selected company database. Definitions must be company-scoped and protected by separate view/manage permissions.

## Formula safety

- Only explicitly supplied metric inputs may be referenced.
- Unknown variables and invalid tokens are rejected.
- Division by zero and decimal overflow are reported as calculation errors, not application crashes.
- Formula text is length-limited before parsing.
- Formulas never receive raw SQL, connection strings, file paths, or arbitrary object references.
- A formula with a zero denominator is marked unavailable for that data snapshot; syntax validation is separate from runtime evaluation.

## Optional Power BI extension

Power BI is an optional online integration, not the analytics engine and not a runtime dependency of ShouTech. If configured by an authorized administrator, a dedicated ribbon command may open embedded Power BI content while a connection and valid embedding configuration are available.

- Do not load Power BI scripts, WebView2 pages, tokens, or network resources during normal startup.
- Do not block native financial analysis while checking Power BI availability.
- Never store Microsoft client secrets or service credentials in the desktop client.
- Do not expose Power BI administration or report-authoring controls to ordinary users.
- If the network is unavailable, hide or disable the optional Power BI entry and keep every native report, formula, dashboard, and chart available.
- Production embedding may require Microsoft capacity and a secured token-issuing backend; this licensing and infrastructure requirement must not be transferred to offline ShouTech customers.

## Acceptance checks

- Disconnect the network before launching ShouTech; native financial analysis must still open and calculate.
- Run with both supported company database modes; the analytics path must use only the active company database.
- Switch company and verify that saved metrics and dashboard layouts do not leak across companies.
- Verify Arabic RTL and English/French/Turkish LTR behavior using the main window's localization and direction services.
- Verify permission denial for dashboard viewing, metric management, and optional Power BI administration independently.
- Verify formula rejection for unknown inputs, malformed syntax, excessive length, division by zero, and overflow.
- Verify chart drill-through opens only records visible to the current user.
