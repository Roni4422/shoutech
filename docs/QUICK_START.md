# ShouTech ERP — Quick Start

This guide takes a new installation from setup to the first posted
invoice. For day-to-day operations see `USER_GUIDE_EN.md`.

## 1. Install

1. Run `ShouTech-ERP-Setup-<version>.exe` and follow the wizard.
   Administrator rights are required; the program installs to
   Program Files.
2. Company data is stored per Windows user under
   `%LOCALAPPDATA%\ShouTech\ERP`, separate from the program files.
   Upgrading replaces program files only and never touches company
   data. Uninstalling asks before deleting company data — answer
   **No** to keep it.
3. Start **ShouTech ERP** from the Start menu.

## 2. First run: language and company

1. On first run, pick the interface language (English is the default;
   Arabic, French, and Turkish are available). The choice is saved
   per user and can be changed later in Options.
2. The company window opens. On a new installation it offers
   **Create Company**, which starts the setup wizard:
   - company name and details;
   - fiscal year start/end and base currency;
   - chart of accounts template;
   - the administrator user name and password for this company;
   - database location (SQLite file by default).
3. Finish the wizard. The company now appears in the company list.
4. If the program is not licensed yet, it says so after the splash
   screen. Choose **Continue to trial** to start the demo on your company, or
   **License** to import a license file / create an activation request.
   The demo allows **50 issued vouchers in total**: each posted journal
   voucher counts once, and each posted invoice counts once because it
   issues its accounting voucher. The 50-document allowance is shared
   across both kinds and has no time limit. Drafts and opening screens
   do not consume a voucher; editing an existing draft does not consume
   one either. Once 50 are issued, business data becomes view-only;
   existing data is preserved and the program offers license activation.

## 3. Sign in

Select the company, then sign in with the administrator credentials
from the wizard. Confirm the company
name in the main window before entering data.

## 4. First invoice

1. Open the sales invoice window from the ribbon.
2. Header: the date defaults to today; the invoice number is assigned
   automatically. Choose the customer, payment method
   (Cash / Credit / Checks), currency, and warehouse.
3. Lines: type part of a item name (or scan its barcode) and pick
   the item; enter quantity and price. Pressing **Enter** moves
   across the row to the next cell, like a spreadsheet.
4. Save, then **Post**. Posting writes the journal entry and stock
   movements; the invoice number and totals are then fixed. Use the
   recycle bin / reversal flows if a posted document must be undone —
   posted documents are never edited in place.
5. Print or export from the same window.

## 5. Backup and restore

- **Backup:** open the backup window from the ribbon, choose the
  company, and run a backup. Keep copies outside the computer
  (external drive or cloud folder). The program warns when the last
  backup is stale.
- **Restore a company:** use **Restore company** in the company
  window and pick the backup. Restore replaces the company database
  with the backup copy — take a fresh backup first if the current
  data matters.
- Back up before every upgrade, even though upgrades preserve data.

## 6. Licensing

Licensing uses an encrypted, signed license file issued for the
customer's company. Device information is recorded inside the file
for identification and vendor comparison; the same valid file still
works on another device. The vendor issues the file, the customer
activates it from within the program, and the licensed modules and
limits take effect immediately. Without an active license, the
program offers the 50-issued-voucher demo or license activation after the
splash screen. The allowance is combined across posted journal vouchers
and posted invoices, with no time limit. Never edit a license file — a modified file is
rejected and grants nothing.

## 7. If something fails

Every error shows a numbered code (for example `CO-3008`). Note the
code and the window name, then check `errors.log` in the log folder
under `%LOCALAPPDATA%\ShouTech\ERP\Logs`. Support will ask for the
code first.
