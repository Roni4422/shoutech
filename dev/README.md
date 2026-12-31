# Developer-only folder

This `dev/` folder is for ShouTech development and vendor license
work only. **Delete the whole `dev/` folder before publishing the
program to customers.** The customer installer must never contain
`dev/`, the license creator, or the developer license file.

## Contents

- `LicenseCreator.exe` — the small vendor program that creates
  encrypted, signed license files, kept as ONE executable file
  only. By the owner's order (2026-12-31) the source files that
  produced it were deleted from the project; the source is
  recoverable only from git history before that commit. The
  private key is never embedded in the executable. It is not
  yet Windows-tested: run it, issue a license with the vendor
  key, and import that license into ShouTech to prove it.
- `developer-license.dat` — the developer license file recognized
  by developer builds. Treat it as a secret: anyone holding it has
  a developer license. Replace it with a file issued from the
  developer's own activation request when that request is available.

## Use the license creator

Double-click `LicenseCreator.exe`: a simple window opens — vendor
private key file, **user email**, **user password** (the small
password the company issued for that email), company, device or
activation request, modules, limits, expiry — then press **Create
license**. Only a PBKDF2 verifier of the password enters the
license, never the password itself; importing the license in the
program asks for the same email and password and refuses
(LIC-8013, attempts limited) when they do not match. The same
window can verify a license file. Command-line use still works
with `genkey`, `issue`, and `verify`; `issue` takes `--email` and
reads the password from `SHOUTECH_ISSUE_PASSWORD` or a masked
prompt, never from an argument. Developer licenses stay unbound.

## Create a license file

Keep the vendor private key outside this repository, for example in
an offline vendor folder. Never put the private key in `dev/`.

From a customer activation request:

```powershell
.\dev\LicenseCreator.exe issue --key C:\VendorKeys\shoutech-vendor-license-private.pem --request activation-request.streq --out license.dat --modules ACC,INV,SALES,PURCH,POS --max-users 10 --max-companies 1 --expires 2027-12-31
```

With typed device information instead of a request file:

```powershell
.\dev\LicenseCreator.exe issue --key C:\VendorKeys\shoutech-vendor-license-private.pem --company "Customer Company" --device-info "customer workstation" --out license.dat --modules all --max-users 10 --max-companies 1 --expires 2027-12-31
```

Developer license:

```powershell
.\dev\LicenseCreator.exe issue --key C:\VendorKeys\shoutech-vendor-license-private.pem --company "ShouTech Developer" --device-info "ShouTech developer workstation" --out dev\developer-license.dat --modules all --max-users 100 --max-companies 100 --expires 2035-12-31 --developer --force
```

Verify a license file:

```powershell
.\dev\LicenseCreator.exe verify --pub C:\VendorKeys\shoutech-vendor-license-public.pem --file license.dat
```

Each issuance appends `issuance-audit.jsonl` beside the output file
unless `--audit` names another file. The audit record contains the
license id, company, modules, limits, expiry, developer flag, and
device-info hash. It contains no private key and no raw serials.

## How the program uses this folder

Developer builds look for `dev/developer-license.dat` by walking up
from the program folder. Customer builds without `dev/` simply have
no developer license. Imported customer licenses are installed as
`cfg/license.dat`, never as the developer license.

## Vendor backup decryptor (BkpDec)

`dev/BkpDec` is the developer-only tool that decrypts a vendor
daily-backup copy with the owner's private key (encrypted PEM file
outside this repository, or PKCS#11/HSM when proven on the owner's
machine). It verifies signature/fingerprint/company/date before
decrypting, writes one restore-ready `.stb` package, and appends
an audit line with the customer request id and identity verifier.
It must never enter the customer installer or shortcuts; the
installer build fails closed if `BkpDec*` leaks into publish
output. No private key ever lives in this repository.

Double-click `BkpDec.exe`: a simple window opens — choose the
backup ZIP, choose the private key file, **Inspect** shows the
company, email and date from the verified manifest, fill the
customer request and identity verifier, press **Decrypt** to get
one restore-ready package plus an audit line. Command-line use
still works:

```powershell
dotnet run --project dev\BkpDec -c Release -- --zip copy.zip --key C:\VendorKeys\vendor-backup-private.pem --out restore.stb --request REQ-123 --verified-by "Owner name"
```
