#nullable enable

using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ShouTech.App.Localization;
using ShouTech.App.Views;
using ShouTech.Domain;

namespace ShouTech.App.Services
{
    /// <summary>
    /// The startup/company license gate. A usable license or active
    /// trial proceeds silently. Otherwise the dialog states the
    /// ACTUAL failure reason from the signed snapshot / trial
    /// evaluation (expired, tampered, binding mismatch, signature
    /// invalid, dongle-bound license without dongle evidence, limit
    /// exceeded, or simply no license) — never a generic claim that
    /// a dongle is missing when no dongle license exists.
    ///
    /// Choices, Contact us first: Contact us (license window),
    /// Trial when a trial can still start, and — when an existing
    /// company is present — Open read-only, so expired trial/license
    /// users can always reach their existing data to view, print,
    /// export, and back it up. Read-only is enforced by the
    /// entitlement layer (CanWrite false; create/edit/post refused).
    /// With no existing company there is nothing to view, so
    /// read-only opening is not offered and company creation stays
    /// behind a usable license/trial.
    /// </summary>
    public static class LicenseGate
    {
        /// <summary>Legacy entry: the caller is opening an existing
        /// company (ComWin), so read-only access is available.</summary>
        public static Task<bool> EnsureAccessAsync(Window? owner)
            => EnsureAccessAsync(owner, hasExistingCompany: true);

        public static async Task<bool> EnsureAccessAsync(Window? owner, bool hasExistingCompany)
        {
            var entitlements = AppHost.Entitlements;
            if (entitlements is null)
                return true;

            var snapshot = await entitlements.RefreshAsync().ConfigureAwait(true);

            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (snapshot.IsUsable)
                {
                    // Locally known company count vs signed limit.
                    var companyCount = await CountCompaniesAsync().ConfigureAwait(true);
                    var limitExceeded = snapshot.MaxCompanies is { } max && companyCount > max;
                    entitlements.ApplyCompanyLimitExceeded(limitExceeded);
                    if (!limitExceeded)
                        return true;

                    var limitWindow = new UnlicensedWin(
                        message: LimitMessage(snapshot, companyCount),
                        canStartTrial: false,
                        canOpenReadOnly: hasExistingCompany) { Owner = owner };
                    limitWindow.ShowDialog();
                    if (limitWindow.Choice == UnlicensedWin.GateChoice.OpenReadOnly && hasExistingCompany)
                        return true;
                    if (limitWindow.Choice == UnlicensedWin.GateChoice.ContactUs)
                    {
                        snapshot = await ContactUsAsync(owner, entitlements).ConfigureAwait(true);
                        continue;
                    }
                    return false;
                }

                entitlements.ApplyCompanyLimitExceeded(false);
                var trial = entitlements.EvaluateTrial();

                // Reinstall detected (Man 2026-12-30): ShouTech was
                // installed on this device before; work stops
                // completely until activation by internet or file.
                // Data is preserved, nothing is deleted, and the
                // activation and contact tools open for the user.
                if (trial.State == TrialState.Reinstalled)
                {
                    var stopWindow = new UnlicensedWin(
                        message: Loc.Get("License.ReinstalledMessage",
                            "ShouTech was installed on this device before and must be activated. Work stops until activation by internet or file. Your data is preserved and nothing was deleted."),
                        canStartTrial: false,
                        canOpenReadOnly: false) { Owner = owner };
                    stopWindow.ShowDialog();
                    LaunchTool("StAct.exe");
                    LaunchTool("StSupp.exe");
                    return false;
                }

                var canStartTrial = trial.State == TrialState.NotStarted;

                var window = new UnlicensedWin(
                    message: FailureMessage(snapshot, trial, canStartTrial),
                    canStartTrial: canStartTrial,
                    canOpenReadOnly: hasExistingCompany) { Owner = owner };
                window.ShowDialog();

                switch (window.Choice)
                {
                    case UnlicensedWin.GateChoice.ContinueTrial when canStartTrial:
                        snapshot = await entitlements.StartTrialAsync().ConfigureAwait(true);
                        if (snapshot.IsUsable)
                            continue; // re-check company limit, then proceed
                        continue;
                    case UnlicensedWin.GateChoice.ContactUs:
                        snapshot = await ContactUsAsync(owner, entitlements).ConfigureAwait(true);
                        continue;
                    case UnlicensedWin.GateChoice.OpenReadOnly when hasExistingCompany:
                        // Existing data, read-only: CanWrite is false
                        // for this snapshot, so create/edit/post are
                        // refused by the entitlement layer while
                        // view/print/export/backup-create stay open.
                        return true;
                    default:
                        return false;
                }
            }

            // Attempts exhausted: this used to return false with only
            // a log line, and the caller shut the program down with
            // no final word. State the reason visibly before exit.
            var exhausted = new InvalidOperationException(
                "Startup license gate closed without a usable license, trial, or read-only choice.");
            AppHost.Errors.Report(
                snapshot.FailureCode ?? ErrorCodes.LicenseNotFound,
                exhausted,
                "LicenseGate.EnsureAccess");
            MessageBox.Show(
                FailureMessage(snapshot, entitlements.EvaluateTrial(), canStartTrial: false),
                "ShouTech ERP",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }


        private static void LaunchTool(string exeName)
        {
            try
            {
                var exe = System.IO.Path.Combine(AppContext.BaseDirectory, exeName);
                if (System.IO.File.Exists(exe))
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = exe,
                            WorkingDirectory = AppContext.BaseDirectory,
                            UseShellExecute = true,
                        });
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.ShellOperationFailed, ex, "LicenseGate.LaunchTool");
            }
        }

        private static async Task<EntitlementSnapshot> ContactUsAsync(
            Window? owner, EntitlementService entitlements)
        {
            var licenseWin = new LicenseWin { Owner = owner };
            licenseWin.ShowDialog();
            return await entitlements.RefreshAsync().ConfigureAwait(true);
        }

        private static async Task<int> CountCompaniesAsync()
        {
            try
            {
                var companies = await CoLocalStore.LoadAsync().ConfigureAwait(true);
                return companies.Count(c => c.Enabled);
            }
            catch (Exception ex)
            {
                // Unknown count must not invent a limit breach; the
                // signed limit is still enforced at company creation
                // through EnsureCanAddCompany where counts are known.
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex, "LicenseGate.CountCompanies");
                return 0;
            }
        }

        private static string LimitMessage(EntitlementSnapshot snapshot, int companyCount)
        {
            var text = Loc.Get("License.LimitExceededMessage",
                "This installation has {0} companies, but the license allows {1}. Existing data can be opened read-only; contact us to upgrade the license.");
            return string.Format(CultureInfo.CurrentCulture, text, companyCount, snapshot.MaxCompanies);
        }

        /// <summary>The actual reason, from the error catalog so it
        /// follows the shell language, plus the read-only note.</summary>
        private static string FailureMessage(
            EntitlementSnapshot snapshot, TrialEvaluation trial, bool canStartTrial)
        {
            // No license and no trial yet: the plain unlicensed
            // message (it no longer claims a dongle was searched).
            if (canStartTrial && snapshot.Status == EntitlementStatus.NotFound)
                return Loc.Get("License.UnlicensedMessage",
                    "No usable license was found. The program runs in demo mode: display only, 50 entries or invoices, most windows disabled.");

            var code = snapshot.FailureCode
                ?? trial.FailureCode
                ?? ErrorCodes.LicenseNotFound;
            var args = code == ErrorCodes.LicenseExpired && snapshot.ExpiresAt is { } expiry
                ? new object[] { expiry.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture) }
                : Array.Empty<object>();
            var info = AppHost.Errors.Resolve(code, args);
            var message = string.IsNullOrWhiteSpace(info.Hint)
                ? info.Message
                : $"{info.Message}\n\n{info.Hint}";
            var viewOnly = Loc.Get("License.ViewOnly",
                "View-only mode: existing data can be viewed, printed and exported; creating, editing and posting are disabled.");
            return $"{message}\n\n{viewOnly}";
        }
    }
}
