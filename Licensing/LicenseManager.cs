using Caupo.Services;
using Caupo.Licensing.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Caupo.Licensing;

public sealed class LicenseManager : IDisposable
{
    private const string ServerKeyId = "caupo-751c6702ded63a08d785b5f5";
    private const string ServerPublicKey = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEwFl+AbiwbYorPTHMAIN5BuV781N7
        wOSmGrniyaoTLrXiGNFvoMKFXJCVaDI4fSwoVuxOMbkrUYVyjSSSP/dUfA==
        -----END PUBLIC KEY-----
        """;

    private readonly LicenseDeviceIdentity _device;
    private readonly LicenseApiClient _api;
    private readonly LicenseValidator _validator;
    private readonly LicenseStorage _storage;
    private static readonly SemaphoreSlim _sync = new(1, 1);
    private bool _disposed;

    public LicenseState State { get; private set; } = LicenseState.NotActivated();
    public PaddleCustomer? LastActivatedCustomer { get; private set; }
    public bool CanOperate => EvaluateLocal().CanOperate;

    public LicenseManager() : this(new Dictionary<string, string>
    {
        [ServerKeyId] = ServerPublicKey
    })
    {
    }

    public LicenseManager(IReadOnlyDictionary<string, string> trustedServerKeys)
    {
        _device = LicenseDeviceIdentity.LoadOrCreate();
        _api = new LicenseApiClient();
        _validator = new LicenseValidator(trustedServerKeys);
        _storage = new LicenseStorage();
    }

    public LicenseState EvaluateLocal()
    {
        ThrowIfDisposed();

        lock (LicenseStorage.BoundLicenseSync)
        {
            try
            {
                LicenseStorage.StoredLicense? stored = _storage.LoadBoundLicense();

                if (stored is null)
                    return State = LicenseState.NotActivated();

                if (!string.Equals(stored.PublicKey, _device.PublicKey, StringComparison.Ordinal))
                {
                    AuditLogService.WriteTechnical("[LICENSING] Javni ključ instalacije ne odgovara sačuvanoj licenci.");
                    return State = new LicenseState(LicenseOperationalStatus.Invalid,
                        "Licenca više ne odgovara ovoj instalaciji Caupa. Kontaktirajte Caupo podršku.");
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;

                if (now < stored.LastCheckedUtc.AddMinutes(-5))
                {
                    AuditLogService.WriteTechnical($"[LICENSING] ClockError: UtcNow={now:O}, LastCheckedUtc={stored.LastCheckedUtc:O}");
                    return State = new LicenseState(LicenseOperationalStatus.ClockError,
                        "Datum i vrijeme računara nisu ispravni. Podesite tačan datum i vrijeme, a zatim ponovo pokrenite Caupo.");
                }

                LicenseState validated = _validator.Validate(stored.Token, stored.DeviceId, _device.FingerprintSha256, now);

                if (validated.Status is not (LicenseOperationalStatus.Active or LicenseOperationalStatus.GracePeriod or LicenseOperationalStatus.Expired))
                    return State = validated;

                if (stored.StatusToken is not null)
                {
                    LicenseState? confirmed = _validator.ValidateStoredStatus(stored.StatusToken, validated, now);

                    if (confirmed is null)
                    {
                        AuditLogService.WriteTechnical("[LICENSING] Validacija sačuvane potvrde statusa licence nije uspjela.");

                        return State = validated with
                        {
                            Status = LicenseOperationalStatus.Invalid,
                            Message = "Nije moguće provjeriti licencu. Povežite računar na internet i ponovo pokrenite Caupo."
                        };
                    }

                    validated = confirmed;
                }

                if (validated.Status is LicenseOperationalStatus.Active or LicenseOperationalStatus.GracePeriod)
                    _storage.UpdateLastChecked(now);

                return State = validated;
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or JsonException)
            {
                AuditLogService.WriteTechnical("[LICENSING] Greška pri učitavanju lokalne licence.", ex);

                return State = new LicenseState(LicenseOperationalStatus.Invalid,
                    "Nije moguće učitati licencu. Kontaktirajte Caupo podršku.");
            }
        }
    }

    public async Task<LicenseState> RefreshAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = EvaluateLocal();

            if (local.Status is LicenseOperationalStatus.NotActivated or LicenseOperationalStatus.ClockError)
                return local;

            try
            {
                LicenseStorage.StoredLicense? stored = _storage.LoadBoundLicense();

                if (stored is null || !string.Equals(stored.PublicKey, _device.PublicKey, StringComparison.Ordinal))
                    return EvaluateLocal();

                DateTimeOffset now = DateTimeOffset.UtcNow;

                if (now < stored.LastCheckedUtc.AddMinutes(-5))
                    return EvaluateLocal();

                LicenseState identity = _validator.Validate(stored.Token, stored.DeviceId, _device.FingerprintSha256, now);

                if (identity.Status is not (LicenseOperationalStatus.Active or LicenseOperationalStatus.GracePeriod or LicenseOperationalStatus.Expired)
                    || string.IsNullOrWhiteSpace(identity.LicenseId) || string.IsNullOrWhiteSpace(identity.DeviceId))
                    return EvaluateLocal();

                LicenseApiClient.LicenseCheckResponse response = await _api.CheckLicenseAsync(
                    _device, identity.LicenseId, identity.DeviceId, cancellationToken);

                now = DateTimeOffset.UtcNow;

                var confirmed = _validator.ValidateServerStatus(
                    response.StatusToken, identity, response.RequestNonce, response.Token, now);

                if (confirmed is null)
                {
                    AuditLogService.WriteTechnical("[LICENSING] Digitalna provjera statusa licence nije uspjela.");
                    return EvaluateLocal();
                }

                if (!string.Equals(response.Status, confirmed.Value.Status, StringComparison.Ordinal)
                    || !string.Equals(response.LicenseId, identity.LicenseId, StringComparison.Ordinal)
                    || !string.Equals(response.DeviceId, identity.DeviceId, StringComparison.Ordinal))
                {
                    AuditLogService.WriteTechnical("[LICENSING] Podaci serverskog odgovora ne odgovaraju potpisanoj potvrdi statusa.");
                    return EvaluateLocal();
                }

                lock (LicenseStorage.BoundLicenseSync)
                {
                    LicenseStorage.StoredLicense? current = _storage.LoadBoundLicense();

                    if (current is null || current.Token != stored.Token || current.DeviceId != stored.DeviceId
                        || current.PublicKey != stored.PublicKey || current.StatusToken != stored.StatusToken)
                        return EvaluateLocal();

                    now = DateTimeOffset.UtcNow;

                    if (now < current.LastCheckedUtc.AddMinutes(-5))
                        return EvaluateLocal();

                    if (confirmed.Value.Status == "active")
                    {
                        LicenseState verified = _validator.Validate(response.Token, identity.DeviceId, _device.FingerprintSha256, now);

                        if (verified.Status is not (LicenseOperationalStatus.Active or LicenseOperationalStatus.GracePeriod or LicenseOperationalStatus.Expired)
                            || verified.LicenseId != identity.LicenseId || verified.DeviceId != identity.DeviceId)
                        {
                            AuditLogService.WriteTechnical("[LICENSING] Obnovljeni licencni token nije prošao validaciju.");
                            return EvaluateLocal();
                        }

                        DateTimeOffset lastChecked = now > current.LastCheckedUtc ? now : current.LastCheckedUtc;

                        _storage.SaveBoundLicense(response.Token, identity.DeviceId, _device.PublicKey, lastChecked);
                    }
                    else
                    {
                        try
                        {
                            if (!_storage.TrySaveServerStatus(response.StatusToken, stored.Token, stored.DeviceId, now))
                                return EvaluateLocal();
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
                        {
                            AuditLogService.WriteTechnical("[LICENSING] Greška pohrane potvrđenog statusa licence.", ex);

                            return State = identity with
                            {
                                Status = LicenseOperationalStatus.Invalid,
                                Message = "Nije moguće sačuvati podatke o licenci. Kontaktirajte Caupo podršku."
                            };
                        }
                    }

                    return EvaluateLocal();
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
                or CryptographicException or UnauthorizedAccessException or InvalidOperationException
                || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                AuditLogService.WriteTechnical("[LICENSING] Provjera licence.", ex);
                return EvaluateLocal();
            }
        }
        finally
        {
            _sync.Release();
        }
    }

    public async Task<PaddleCatalogResponse> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return await _api.GetCatalogAsync(cancellationToken);
    }

    public async Task<LicenseState> StartTrialAsync(PaddleCustomer customer, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(customer);
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = EvaluateLocal();

            if (local.Status != LicenseOperationalStatus.NotActivated)
                throw new InvalidOperationException("Na ovom računaru već postoji licenca za Caupo.");

            LastActivatedCustomer = null;

            LicenseClaimResponse response = await _api.StartTrialAsync(_device, customer, cancellationToken);

            if (response.Status != "active" || string.IsNullOrWhiteSpace(response.Token)
                || string.IsNullOrWhiteSpace(response.LicenseId) || string.IsNullOrWhiteSpace(response.DeviceId)
                || response.Customer is null)
            {
                AuditLogService.WriteTechnical("[LICENSING] Server nije odobrio aktivaciju probne licence.");

                return State = new LicenseState(LicenseOperationalStatus.Invalid,
                    "Probnu verziju nije moguće aktivirati.");
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            LicenseState verified = _validator.Validate(response.Token, response.DeviceId, _device.FingerprintSha256, now);

            if (verified.Status != LicenseOperationalStatus.Active || !verified.IsTrial
                || verified.LicenseId != response.LicenseId || verified.DeviceId != response.DeviceId)
            {
                AuditLogService.WriteTechnical($"[LICENSING] Digitalna provjera probne licence nije uspjela. Status={verified.Status}");

                return State = new LicenseState(LicenseOperationalStatus.Invalid,
                    "Aktivacija probne verzije nije uspjela. Kontaktirajte Caupo podršku.");
            }

            _storage.SaveBoundLicense(response.Token, response.DeviceId, _device.PublicKey, now);

            LastActivatedCustomer = response.Customer;
            return State = verified;
        }
        finally
        {
            _sync.Release();
        }
    }

    public async Task<PaddleCustomer> GetTrialCustomerAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = RequireTrialLicense();
            CustomerLicensesResponse overview = await LoadCustomerLicensesAsync(local, null, cancellationToken);

            return overview.Customer
                ?? throw new InvalidOperationException("Nije moguće učitati podatke o vašoj firmi.");
        }
        finally
        {
            _sync.Release();
        }
    }

    public LicenseStorage.PendingTrialPurchase? GetPendingTrialPurchase()
    {
        ThrowIfDisposed();

        LicenseState local = RequireTrialLicense();
        LicenseStorage.PendingTrialPurchase? purchase = _storage.LoadPendingTrialPurchase();

        if (purchase is not null && !string.Equals(purchase.LicenseId, local.LicenseId, StringComparison.Ordinal))
            throw new InvalidOperationException("Ova kupovina ne pripada vašoj trenutnoj licenci. Kontaktirajte Caupo podršku.");

        return purchase;
    }

    public async Task<CheckoutResponse> StartTrialPurchaseAsync(
        int planId, int quantity, string renewal, string requestToken, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = RequireTrialLicense();
            LicenseStorage.PendingTrialPurchase? purchase = _storage.LoadPendingTrialPurchase();

            if (purchase is not null)
            {
                if (purchase.LicenseId != local.LicenseId)
                    throw new InvalidOperationException("Ova kupovina ne pripada vašoj trenutnoj licenci. Kontaktirajte Caupo podršku.");

                if (purchase.RequestToken != requestToken || purchase.PlanId != planId
                    || purchase.Quantity != quantity || purchase.Renewal != renewal)
                    throw new InvalidOperationException("Već ste započeli kupovinu. Prvo završite tu kupovinu.");
            }
            else
            {
                purchase = new LicenseStorage.PendingTrialPurchase
                {
                    LicenseId = local.LicenseId!,
                    RequestToken = requestToken,
                    PlanId = planId,
                    Quantity = quantity,
                    Renewal = renewal
                };

                _storage.SavePendingTrialPurchase(purchase);
            }

            try
            {
                if (purchase.TransactionId is not null)
                {
                    CustomerLicensesResponse overview = await LoadCustomerLicensesAsync(
                        local, purchase.TransactionId, cancellationToken);

                    if (overview.Order?.OrderType == "new_purchase" && overview.Order.Status == "canceled")
                    {
                        _storage.ClearPendingTrialPurchase();
                        throw new InvalidOperationException("Prethodna kupovina je otkazana. Pokrenite novu kupovinu.");
                    }
                }

                CheckoutResponse result = await _api.StartTrialPurchaseAsync(
                    _device, local.DeviceId!, purchase.PlanId, purchase.Quantity,
                    purchase.Renewal, purchase.RequestToken, cancellationToken);

                if (purchase.TransactionId is not null && purchase.TransactionId != result.TransactionId)
                {
                    AuditLogService.WriteTechnical("[LICENSING] Server je vratio drugu transakciju za započetu kupovinu.");

                    throw new InvalidOperationException(
                        "Nije moguće nastaviti započetu kupovinu. Kontaktirajte Caupo podršku.");
                }

                purchase.TransactionId = result.TransactionId;
                _storage.SavePendingTrialPurchase(purchase);

                return result;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict
                && ex.Message == "Prethodna Paddle transakcija je otkazana. Potrebna je nova narudžba.")
            {
                _storage.ClearPendingTrialPurchase();
                throw;
            }
        }
        finally
        {
            _sync.Release();
        }
    }

    public void ClearCompletedTrialPurchase(string transactionId, string requestToken)
    {
        ThrowIfDisposed();

        LicenseState local = EvaluateLocal();

        if (!local.CanOperate || local.IsTrial)
            throw new InvalidOperationException("Vaša nova licenca još nije aktivirana.");

        try
        {
            LicenseStorage.PendingTrialPurchase? purchase = _storage.LoadPendingTrialPurchase();

            if (purchase is not null && purchase.TransactionId == transactionId && purchase.RequestToken == requestToken)
                _storage.ClearPendingTrialPurchase();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            AuditLogService.WriteTechnical("[LICENSING] Greška pri uklanjanju završene Trial kupovine.", ex);
        }
    }

    private LicenseState RequireTrialLicense()
    {
        LicenseState local = EvaluateLocal();

        if (!local.IsTrial || local.Status is not (LicenseOperationalStatus.Active
            or LicenseOperationalStatus.GracePeriod or LicenseOperationalStatus.Expired)
            || string.IsNullOrWhiteSpace(local.LicenseId) || string.IsNullOrWhiteSpace(local.DeviceId))
            throw new InvalidOperationException("Za ovu radnju potrebna je probna licenca ovog računara.");

        return local;
    }

    public async Task<CheckoutResponse> StartPurchaseAsync(
        PaddleCustomer customer, int planId, int quantity, string renewal, string requestToken,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            return await _api.StartCheckoutAsync(customer, planId, quantity, renewal, requestToken, cancellationToken);
        }
        finally
        {
            _sync.Release();
        }
    }

    public Task<LicenseApiClient.WpfLicenseResult> GetWpfLicenseAsync(
      string transactionId, string requestToken, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return _api.GetWpfLicenseAsync(transactionId, requestToken, cancellationToken);
    }

    public async Task<CustomerLicensesResponse> GetCustomerLicensesAsync(
        string? transactionId = null, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = RequireLocalLicense();
            return await LoadCustomerLicensesAsync(local, transactionId, cancellationToken);
        }
        finally
        {
            _sync.Release();
        }
    }

    public async Task<string> GetBillingPortalUrlAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = RequireLocalLicense();
            return await _api.GetBillingPortalUrlAsync(_device, local.DeviceId!, cancellationToken);
        }
        finally
        {
            _sync.Release();
        }
    }

    public async Task<LicenseApiClient.SubscriptionCancellationResponse> CancelLocalSubscriptionAsync(
        int subscriptionId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = RequireLocalLicense();
            CustomerLicensesResponse overview = await LoadCustomerLicensesAsync(local, null, cancellationToken);

            CustomerLicense? license = overview.Licenses.FirstOrDefault(x =>
                string.Equals(x.LicensePublicId, local.LicenseId, StringComparison.OrdinalIgnoreCase));

            CustomerLicenseSubscription? subscription = license?.Subscription;

            if (subscription == null || subscription.Id != subscriptionId || subscription.CancelAtPeriodEnd
                || subscription.Status is not ("active" or "past_due"))
                throw new InvalidOperationException("Automatsku obnovu trenutno nije moguće otkazati.");

            LicenseApiClient.SubscriptionCancellationResponse result = await _api.CancelSubscriptionAsync(
                _device, local.DeviceId!, subscriptionId, cancellationToken);

            if (result.SubscriptionId != subscriptionId || result.Status is not ("cancellation_scheduled" or "canceled"))
            {
                AuditLogService.WriteTechnical("[LICENSING] Server nije potvrdio otkazivanje automatske obnove.");

                throw new InvalidOperationException(
                    "Otkazivanje automatske obnove nije potvrđeno. Pokušajte ponovo kasnije.");
            }

            return result;
        }
        finally
        {
            _sync.Release();
        }
    }

    public async Task<CheckoutResponse> StartLicenseRenewalAsync(
        int licenseId, int planId, string requestToken, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = RequireLocalLicense();
            CustomerLicensesResponse overview = await LoadCustomerLicensesAsync(local, null, cancellationToken);

            CustomerLicense? license = overview.Licenses.FirstOrDefault(x =>
                x.LicenseId == licenseId && string.Equals(x.LicensePublicId, local.LicenseId, StringComparison.OrdinalIgnoreCase));

            if (license == null || license.Plan.Id != planId || !license.CanRenew)
                throw new InvalidOperationException("Ovu licencu trenutno nije moguće ručno obnoviti.");

            return await _api.StartLicenseRenewalAsync(_device, local.DeviceId!, licenseId, planId, requestToken, cancellationToken);
        }
        finally
        {
            _sync.Release();
        }
    }

    public async Task<CheckoutResponse> StartSubscriptionRenewalAsync(
        int licenseId, int planId, string requestToken, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = RequireLocalLicense();
            CustomerLicensesResponse overview = await LoadCustomerLicensesAsync(local, null, cancellationToken);

            CustomerLicense? license = overview.Licenses.FirstOrDefault(x =>
                x.LicenseId == licenseId && string.Equals(x.LicensePublicId, local.LicenseId, StringComparison.OrdinalIgnoreCase));

            if (license == null || license.Plan.Id != planId || !license.CanResubscribe)
                throw new InvalidOperationException("Automatsku obnovu ove licence trenutno nije moguće uključiti.");

            return await _api.StartSubscriptionRenewalAsync(_device, local.DeviceId!, licenseId, planId, requestToken, cancellationToken);
        }
        finally
        {
            _sync.Release();
        }
    }

    public async Task<CheckoutResponse> StartAdditionalLicensesAsync(
        int planId, int quantity, string renewal, string requestToken, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LicenseState local = RequireLocalLicense();
            return await _api.StartAdditionalLicensesAsync(_device, local.DeviceId!, planId, quantity, renewal, requestToken, cancellationToken);
        }
        finally
        {
            _sync.Release();
        }
    }

    private LicenseState RequireLocalLicense()
    {
        LicenseState local = EvaluateLocal();

        if (!local.CanOperate || string.IsNullOrWhiteSpace(local.LicenseId) || string.IsNullOrWhiteSpace(local.DeviceId))
            throw new InvalidOperationException("Za ovu radnju potrebna je važeća licenca ovog računara.");

        return local;
    }

    private async Task<CustomerLicensesResponse> LoadCustomerLicensesAsync(
        LicenseState local, string? transactionId, CancellationToken cancellationToken)
    {
        CustomerLicensesResponse result = await _api.GetCustomerLicensesAsync(_device, local.DeviceId!, transactionId, cancellationToken);

        if (result.Customer is null || result.Licenses is null || !result.Licenses.Any(x =>
            string.Equals(x.LicensePublicId, local.LicenseId, StringComparison.OrdinalIgnoreCase)))
        {
            AuditLogService.WriteTechnical("[LICENSING] Server nije vratio podatke kupca ili lokalne licence.");

            throw new InvalidOperationException("Nije moguće učitati podatke o vašoj licenci.");
        }

        if (transactionId != null && (result.Order == null
            || !string.Equals(result.Order.TransactionId, transactionId, StringComparison.Ordinal)))
        {
            AuditLogService.WriteTechnical("[LICENSING] Server nije potvrdio traženu transakciju.");

            throw new InvalidOperationException("Potvrda kupovine još nije dostupna.");
        }

        return result;
    }

    public async Task<LicenseState> ActivateAsync(string licenseKey, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _sync.WaitAsync(cancellationToken);

        try
        {
            LastActivatedCustomer = null;

            LicenseClaimResponse response = await _api.ActivateAsync(_device, licenseKey, cancellationToken);

            if (response.Status != "active" || string.IsNullOrWhiteSpace(response.Token)
                || string.IsNullOrWhiteSpace(response.DeviceId))
            {
                AuditLogService.WriteTechnical("[LICENSING] Server nije odobrio aktivaciju licence.");

                return State = new LicenseState(LicenseOperationalStatus.Invalid,
                    "Licencu nije moguće aktivirati.");
            }

            LicenseState verified = _validator.Validate(
                response.Token, response.DeviceId, _device.FingerprintSha256, DateTimeOffset.UtcNow);

            if (verified.Status is not (LicenseOperationalStatus.Active or LicenseOperationalStatus.GracePeriod)
                || verified.LicenseId != response.LicenseId || verified.DeviceId != response.DeviceId)
            {
                AuditLogService.WriteTechnical($"[LICENSING] Digitalna provjera licence nije uspjela. Status={verified.Status}");

                return State = new LicenseState(LicenseOperationalStatus.Invalid,
                    "Aktivacija licence nije uspjela. Kontaktirajte Caupo podršku.");
            }

            _storage.SaveBoundLicense(response.Token, response.DeviceId, _device.PublicKey, DateTimeOffset.UtcNow);

            LastActivatedCustomer = response.Customer;
            return State = verified;
        }
        finally
        {
            _sync.Release();
        }
    }

    public Task<LicenseState> ActivateManualAsync(string licenseKey, CancellationToken cancellationToken = default) =>
        ActivateAsync(licenseKey, cancellationToken);

    public Task<LicenseState> InitializeAsync(CancellationToken cancellationToken = default) =>
        RefreshAsync(cancellationToken);

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _api.Dispose();
        _validator.Dispose();
        _device.Dispose();
    }
}