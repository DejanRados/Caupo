using Caupo.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Caupo.Licensing;

public sealed class LicenseValidator : IDisposable
{
    private const string Issuer = "https://caupo.app";
    private const string Audience = "caupo-pos";
    private const string StatusAudience = "caupo-license-status";
    private static readonly TimeSpan GracePeriod = TimeSpan.FromDays(7);

    private readonly Dictionary<string, ECDsa> _trustedKeys = new(StringComparer.Ordinal);

    public LicenseValidator(IReadOnlyDictionary<string, string> trustedPublicKeys)
    {
        if (trustedPublicKeys.Count == 0)
            throw new ArgumentException("Nije konfigurisan javni ključ licencnog servera.");

        try
        {
            foreach (var pair in trustedPublicKeys)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    throw new ArgumentException("Neispravan ID potpisnog ključa.");

                ECDsa key = ECDsa.Create();

                try
                {
                    key.ImportFromPem(pair.Value);

                    if (key.KeySize != 256)
                        throw new CryptographicException("Server mora koristiti ECDSA P-256.");

                    _trustedKeys.Add(pair.Key, key);
                }
                catch
                {
                    key.Dispose();
                    throw;
                }
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public LicenseState Validate(string token, string expectedDeviceId, string expectedFingerprint, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 65536
            || string.IsNullOrWhiteSpace(expectedDeviceId)
            || string.IsNullOrWhiteSpace(expectedFingerprint)
            || !Regex.IsMatch(expectedFingerprint, @"\A[a-f0-9]{64}\z"))
            return Invalid();

        try
        {
            using JsonDocument? payload = ReadVerifiedPayload(token);

            if (payload is null)
                return Invalid();

            JsonElement p = payload.RootElement;

            if (ReadString(p, "iss") != Issuer || !ValidAudience(p)
                || ReadString(p, "device_id") != expectedDeviceId)
                return Invalid();

            string? licenseId = ReadString(p, "license_id");
            string? deviceId = ReadString(p, "device_id");
            string? planCode = ReadString(p, "plan_code");
            string? fingerprint = ReadString(p, "fingerprint_sha256");

            if (string.IsNullOrWhiteSpace(licenseId) || string.IsNullOrWhiteSpace(planCode)
                || string.IsNullOrWhiteSpace(fingerprint)
                || !Regex.IsMatch(fingerprint, @"\A[a-f0-9]{64}\z"))
                return Invalid();

            if (!string.Equals(fingerprint, expectedFingerprint, StringComparison.Ordinal))
            {
                AuditLogService.WriteTechnical("[LICENSING] Hardverski identitet računara ne odgovara licenci.");
                return new LicenseState(LicenseOperationalStatus.Invalid,
                    "Licenca više ne odgovara ovom računaru. Kontaktirajte Caupo podršku.");
            }

            if (!TryUnixTime(p, "iat", out DateTimeOffset issuedAt)
                || !TryUnixTime(p, "nbf", out DateTimeOffset notBefore)
                || !TryUnixTime(p, "exp", out DateTimeOffset expiresAt)
                || !TryPaidUntil(p, out DateTimeOffset paidUntil))
                return Invalid();

            if (notBefore > issuedAt || paidUntil <= issuedAt || issuedAt > utcNow.AddMinutes(5)
                || notBefore > utcNow.AddMinutes(5)
                || expiresAt < paidUntil
                || expiresAt > paidUntil.Add(GracePeriod).AddSeconds(1))
                return Invalid();

            return CreateTimedState(licenseId, deviceId, planCode, fingerprint, paidUntil, expiresAt, utcNow);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException
            or ArgumentException or InvalidOperationException or OverflowException)
        {
            AuditLogService.WriteTechnical("[LICENSING] Greška pri validaciji licence.", ex);
            return Invalid();
        }
    }

    public (string Status, LicenseState State)? ValidateServerStatus(
        string statusToken, LicenseState license, string expectedNonce, string? activeToken, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(expectedNonce)
            || !Regex.IsMatch(expectedNonce, @"\A[a-f0-9]{32}\z"))
            return null;

        return ValidateStatus(statusToken, license, expectedNonce, activeToken, utcNow);
    }

    public LicenseState? ValidateStoredStatus(string statusToken, LicenseState license, DateTimeOffset utcNow)
    {
        return ValidateStatus(statusToken, license, null, null, utcNow)?.State;
    }

    private (string Status, LicenseState State)? ValidateStatus(
        string statusToken, LicenseState license, string? expectedNonce, string? activeToken, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(statusToken) || statusToken.Length > 65536
            || string.IsNullOrWhiteSpace(license.LicenseId)
            || string.IsNullOrWhiteSpace(license.DeviceId)
            || string.IsNullOrWhiteSpace(license.PlanCode)
            || string.IsNullOrWhiteSpace(license.FingerprintSha256))
            return null;

        try
        {
            using JsonDocument? payload = ReadVerifiedPayload(statusToken);

            if (payload is null)
                return null;

            JsonElement p = payload.RootElement;

            if (ReadString(p, "iss") != Issuer || ReadString(p, "aud") != StatusAudience
                || ReadString(p, "license_id") != license.LicenseId
                || ReadString(p, "device_id") != license.DeviceId
                || ReadString(p, "fingerprint_sha256") != license.FingerprintSha256)
                return null;

            string? nonce = ReadString(p, "nonce");
            string? status = ReadString(p, "status");

            if (nonce is null || !Regex.IsMatch(nonce, @"\A[a-f0-9]{32}\z")
                || status is not ("active" or "inactive" or "grace_period" or "expired"))
                return null;

            if (!TryUnixTime(p, "iat", out DateTimeOffset issuedAt)
                || !TryUnixTime(p, "nbf", out DateTimeOffset notBefore)
                || !TryUnixTime(p, "exp", out DateTimeOffset expiresAt)
                || notBefore != issuedAt || expiresAt != issuedAt.AddMinutes(5))
                return null;

            if (expectedNonce is not null)
            {
                if (nonce != expectedNonce || issuedAt > utcNow.AddMinutes(5) || utcNow >= expiresAt)
                    return null;
            }
            else if (status == "active")
            {
                return null;
            }

            if (status != "active"
                && (!p.TryGetProperty("token_sha256", out JsonElement tokenHash)
                    || tokenHash.ValueKind != JsonValueKind.Null))
                return null;

            if (status == "inactive")
            {
                return (status, license with
                {
                    Status = LicenseOperationalStatus.Invalid,
                    Message = "Vaša licenca je deaktivirana. Kontaktirajte Caupo podršku."
                });
            }

            if (!TryPaidUntil(p, out DateTimeOffset paidUntil)
                || !TryUtcDate(p, "grace_until", out DateTimeOffset graceUntil)
                || graceUntil != paidUntil.Add(GracePeriod))
                return null;

            if (status == "active")
            {
                if (string.IsNullOrWhiteSpace(activeToken) || activeToken.Length > 65536)
                    return null;

                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(activeToken))).ToLowerInvariant();

                if (ReadString(p, "token_sha256") != hash)
                    return null;

                LicenseState verified = Validate(activeToken, license.DeviceId, license.FingerprintSha256, utcNow);

                if (verified.Status is not (LicenseOperationalStatus.Active
                    or LicenseOperationalStatus.GracePeriod or LicenseOperationalStatus.Expired)
                    || verified.LicenseId != license.LicenseId
                    || verified.DeviceId != license.DeviceId
                    || verified.PaidUntil != paidUntil
                    || verified.GraceUntil != graceUntil)
                    return null;

                return (status, verified);
            }

            if (status == "expired" || utcNow >= graceUntil)
            {
                return (status, license with
                {
                    Status = LicenseOperationalStatus.Expired,
                    Message = license.IsTrial ? "Vaš probni period je istekao." : "Vaša licenca je istekla.",
                    PaidUntil = paidUntil,
                    GraceUntil = graceUntil
                });
            }

            return (status, license with
            {
                Status = LicenseOperationalStatus.GracePeriod,
                Message = GraceMessage(license.IsTrial),
                PaidUntil = paidUntil,
                GraceUntil = graceUntil
            });
        }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException
            or ArgumentException or InvalidOperationException or OverflowException)
        {
            AuditLogService.WriteTechnical("[LICENSING] Greška pri validaciji statusa licence.", ex);
            return null;
        }
    }

    private JsonDocument? ReadVerifiedPayload(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 65536)
            return null;

        string[] parts = token.Split('.');

        if (parts.Length != 3)
            return null;

        byte[] headerBytes = Decode(parts[0]);
        byte[] signature = Decode(parts[2]);

        if (signature.Length != 64)
            return null;

        using JsonDocument header = JsonDocument.Parse(headerBytes);
        JsonElement h = header.RootElement;

        if (!h.TryGetProperty("alg", out JsonElement algorithm) || algorithm.GetString() != "ES256"
            || !h.TryGetProperty("kid", out JsonElement keyId) || keyId.ValueKind != JsonValueKind.String
            || !_trustedKeys.TryGetValue(keyId.GetString()!, out ECDsa? key))
            return null;

        byte[] signedBytes = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);

        if (!key.VerifyData(signedBytes, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            return null;

        return JsonDocument.Parse(Decode(parts[1]));
    }

    private static LicenseState CreateTimedState(
        string licenseId, string? deviceId, string planCode, string fingerprint,
        DateTimeOffset paidUntil, DateTimeOffset expiresAt, DateTimeOffset utcNow)
    {
        bool isTrial = planCode == "trial";

        if (utcNow >= expiresAt)
            return new LicenseState(LicenseOperationalStatus.Expired,
                isTrial ? "Vaš probni period je istekao." : "Vaša licenca je istekla.",
                licenseId, deviceId, paidUntil, expiresAt, planCode, fingerprint);

        if (utcNow >= paidUntil)
            return new LicenseState(LicenseOperationalStatus.GracePeriod, GraceMessage(isTrial),
                licenseId, deviceId, paidUntil, expiresAt, planCode, fingerprint);

        return new LicenseState(LicenseOperationalStatus.Active,
            isTrial ? "Probna verzija je aktivna." : "Licenca je važeća.",
            licenseId, deviceId, paidUntil, expiresAt, planCode, fingerprint);
    }

    private static string GraceMessage(bool isTrial) => isTrial
        ? "Vaš probni period uskoro ističe. Za nastavak rada kupite licencu."
        : "Nakon isteka licence možete nastaviti raditi još najviše 7 dana. Obnovite licencu na vrijeme.";

    private static bool ValidAudience(JsonElement payload)
    {
        if (!payload.TryGetProperty("aud", out JsonElement audience))
            return false;

        if (audience.ValueKind == JsonValueKind.String)
            return audience.GetString() == Audience;

        if (audience.ValueKind != JsonValueKind.Array)
            return false;

        foreach (JsonElement item in audience.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() == Audience)
                return true;
        }

        return false;
    }

    private static string? ReadString(JsonElement json, string name)
    {
        return json.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool TryUnixTime(JsonElement json, string name, out DateTimeOffset result)
    {
        result = default;

        if (!json.TryGetProperty(name, out JsonElement value) || !value.TryGetInt64(out long seconds))
            return false;

        try
        {
            result = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryPaidUntil(JsonElement json, out DateTimeOffset result) =>
        TryUtcDate(json, "paid_until", out result);

    private static bool TryUtcDate(JsonElement json, string name, out DateTimeOffset result)
    {
        result = default;
        string? value = ReadString(json, name);

        return value is not null && value.EndsWith('Z')
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out result);
    }

    private static byte[] Decode(string value)
    {
        if (value.Length == 0 || value.Length > 65536)
            throw new FormatException("Neispravan JWT segment.");

        string normalized = value.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight((normalized.Length + 3) / 4 * 4, '=');

        return Convert.FromBase64String(normalized);
    }

    private static LicenseState Invalid()
    {
        AuditLogService.WriteTechnical("[LICENSING] Digitalni potpis ili sadržaj licence nije ispravan.");
        return new LicenseState(LicenseOperationalStatus.Invalid,
            "Vašu licencu nije moguće provjeriti. Kontaktirajte Caupo podršku.");
    }

    public void Dispose()
    {
        foreach (ECDsa key in _trustedKeys.Values)
            key.Dispose();

        _trustedKeys.Clear();
    }
}