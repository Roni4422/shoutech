// ========================================================================
// FILE: Services/Activation.cs
// PROJECT: SHOUTECH ERP — activation-file flow, app side
//          (owner directive 2026-12-02)
//
// Builds the activation request from the live installation
// (fingerprint hashes, company, requested scope, app version,
// trial id) and, when a server is configured, sends the same
// request through the existing activation seam: the server's
// signed entitlements envelope returns and is installed through
// the same verified import path as a file. No business data is
// ever part of a request (ActivationCore's allowlist payload).
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.App.Navigation;
using ShouTech.Domain;

namespace ShouTech.App.Services
{
    public sealed class ActivationSvc
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        private readonly InstallationKeyStore _keyStore;
        private readonly FingerprintSvc _fingerprint;
        private readonly ILogServ _log;
        private readonly Func<string?> _baseUrl;
        private readonly HttpClient _http;

        public ActivationSvc(
            InstallationKeyStore keyStore,
            FingerprintSvc fingerprint,
            ILogServ log,
            Func<string?>? baseUrl = null,
            HttpClient? http = null)
        {
            _keyStore = keyStore;
            _fingerprint = fingerprint;
            _log = log;
            _baseUrl = baseUrl ?? (() => AppCfgSvc.Current.Licensing?.Activation?.ActivationServer);
            _http = http ?? Http;
        }

        /// <summary>True only for an allowed HTTPS activation
        /// endpoint; a plaintext/invalid configured URL counts as
        /// not configured and is never called.</summary>
        public bool ServerConfigured => SecureEndpoint.IsAllowedBaseUrl(_baseUrl());

        /// <summary>Builds the signed request envelope from the
        /// live installation. Requested scope defaults to the full
        /// module set (the trial's scope); the vendor's issued
        /// file decides the granted scope.</summary>
        public Task<string> BuildRequestAsync(CancellationToken ct = default)
            => BuildRequestAsync(null, ct);

        public async Task<string> BuildRequestAsync(
            IEnumerable<string>? requestedAddOnModules,
            CancellationToken ct = default)
        {
            var companyCode = AppState.CurrentCompanyCode ?? string.Empty;
            var companyName = string.Empty;
            try
            {
                var companies = await CoLocalStore.LoadAllAsync().ConfigureAwait(false);
                var current = companies.FirstOrDefault(c =>
                    string.Equals(c.Code, companyCode, StringComparison.OrdinalIgnoreCase));
                companyName = current?.NameEn ?? current?.Name ?? string.Empty;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ActivationRequestInvalid, ex, "Activation.BuildRequest.Company");
            }

            var snapshot = AppHost.Entitlements?.Current;
            IEnumerable<string> moduleScope = requestedAddOnModules is null
                ? DevModeProvider.AllModules
                : ModuleMap.ResolveRequestedModules(requestedAddOnModules);
            var requestedModules = ModuleMap.MergeExistingModules(
                moduleScope,
                snapshot?.Modules,
                preserveExisting: snapshot is { IsTrial: false });

            var payload = new ActivationRequestPayload
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Fingerprint = new Dictionary<string, string>(_fingerprint.Collect().Components),
                CompanyCode = companyCode,
                CompanyName = companyName,
                RequestedModules = requestedModules.ToList(),
                RequestedMaxUsers = snapshot?.MaxUsers,
                RequestedMaxCompanies = snapshot?.MaxCompanies,
                RequestedMaxDevices = snapshot?.MaxDevices,
                AppVersion = AppHost.DeviceInfo?.Current.AppVersion ?? string.Empty,
                TrialId = snapshot is { IsTrial: true } ? snapshot.LicenseId : null,
                RequestedAtUtc = DateTime.UtcNow
            };

            return ActivationCore.CreateRequest(payload, _keyStore.Key);
        }

        /// <summary>Sends the request to the configured server and
        /// installs the signed activation envelope it returns —
        /// through the same verified import as a file, so a bad
        /// response installs nothing. Returns the refreshed
        /// snapshot, or null when no server is configured / the
        /// server returned no signed activation.</summary>
        public Task<EntitlementSnapshot?> SendRequestOnlineAsync(
            IEntitlementService entitlements, CancellationToken ct = default)
            => SendRequestOnlineAsync(entitlements, null, ct);

        public async Task<EntitlementSnapshot?> SendRequestOnlineAsync(
            IEntitlementService entitlements,
            IEnumerable<string>? requestedAddOnModules,
            CancellationToken ct = default)
        {
            var baseUrl = _baseUrl();
            if (string.IsNullOrWhiteSpace(baseUrl))
                return null;
            if (!SecureEndpoint.TryCreate(baseUrl, "/license/activate-request", out var url))
            {
                _log.LogWarning("Activation",
                    "Activation server is not an allowed HTTPS endpoint — refusing to send the activation request.");
                return null;
            }

            var requestJson = await BuildRequestAsync(requestedAddOnModules, ct).ConfigureAwait(false);

            string body;
            try
            {
                using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                using var response = await _http.PostAsync(url, content, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    _log.LogInfo("Activation",
                        $"Activation request returned {(int)response.StatusCode} — no activation installed.");
                    return null;
                }
                body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _log.LogInfo("Activation", $"Activation server unavailable ({ex.GetType().Name}).");
                return null;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Activation.SendRequest");
                return null;
            }

            string? envelopeJson = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("entitlements", out var claim) &&
                    claim.ValueKind == JsonValueKind.Object)
                {
                    envelopeJson = claim.GetRawText();
                }
            }
            catch (JsonException ex)
            {
                AppHost.Errors.Report(ErrorCodes.ActivationRequestInvalid, ex, "Activation.SendRequest.Parse");
                return null;
            }

            if (string.IsNullOrWhiteSpace(envelopeJson))
            {
                _log.LogInfo("Activation", "Activation response carried no signed entitlements — not installing.");
                return null;
            }

            // Install through the verified import path: signature
            // and fingerprint are checked before anything applies.
            var tempPath = Path.Combine(Path.GetTempPath(), $"shoutech-activation-{Guid.NewGuid():N}.dat");
            try
            {
                await File.WriteAllTextAsync(tempPath, envelopeJson, ct).ConfigureAwait(false);
                return await entitlements.ImportLicenseFileAsync(tempPath, ct).ConfigureAwait(false);
            }
            finally
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Activation.SendRequest.Cleanup"); }
            }
        }
    }
}
