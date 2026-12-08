#nullable enable

using System.Threading.Tasks;
using System.Windows;
using ShouTech.App.Views;
using ShouTech.Domain;

namespace ShouTech.App.Services
{
    /// <summary>
    /// The startup/company license gate (owner directive
    /// 2026-12-02): a valid license proceeds silently, an active
    /// trial proceeds, otherwise the unlicensed message (neither
    /// dongle nor license file found; trial of 15 days or 100
    /// journal vouchers) offers Contact us first and Trial
    /// second; Contact us opens the license window. An expired
    /// or tampered trial offers Contact us or Close with the
    /// data preserved. The gate
    /// never strands the user without a path.
    /// </summary>
    public static class LicenseGate
    {
        public static async Task<bool> EnsureAccessAsync(Window owner)
        {
            var entitlements = AppHost.Entitlements;
            if (entitlements is null)
                return true;

            var snapshot = await entitlements.RefreshAsync().ConfigureAwait(true);
            if (snapshot.IsUsable)
                return true;

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var trial = entitlements.EvaluateTrial();
                var expired = trial.State is TrialState.Expired or TrialState.Tampered or TrialState.ForeignDevice
                              || snapshot.Status == EntitlementStatus.Expired;

                var window = new UnlicensedWin(expired) { Owner = owner };
                window.ShowDialog();

                if (window.Choice == UnlicensedWin.GateChoice.ContinueTrial && !expired)
                {
                    snapshot = await entitlements.StartTrialAsync().ConfigureAwait(true);
                    if (snapshot.IsUsable)
                        return true;
                    continue;
                }

                if (window.Choice == UnlicensedWin.GateChoice.ContactUs)
                {
                    var licenseWin = new LicenseWin { Owner = owner };
                    licenseWin.ShowDialog();
                    snapshot = await entitlements.RefreshAsync().ConfigureAwait(true);
                    if (snapshot.IsUsable)
                        return true;
                    continue;
                }

                return false;
            }

            AppHost.Errors.Report(
                ErrorCodes.LicenseNotFound,
                new System.InvalidOperationException("Startup license gate closed without a usable license or trial."),
                "LicenseGate.EnsureAccess");
            return false;
        }
    }
}
