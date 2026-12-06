using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Caupo.Licensing;

public sealed class LicenseStorage
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Caupo-Licensing-Storage-v2");
    internal static readonly object BoundLicenseSync = new();

    private readonly string _directory;

    public LicenseStorage()
    {
        _directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Caupo", "Licensing");

        Directory.CreateDirectory(_directory);
    }

    public sealed class StoredLicense
    {
        public string Token { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string PublicKey { get; set; } = string.Empty;
        public DateTimeOffset LastCheckedUtc { get; set; }
        public string? StatusToken { get; set; }
    }

    public sealed class PendingTrialPurchase
    {
        public string LicenseId { get; set; } = string.Empty;
        public string RequestToken { get; set; } = string.Empty;
        public int PlanId { get; set; }
        public int Quantity { get; set; }
        public string Renewal { get; set; } = string.Empty;
        public string? TransactionId { get; set; }
    }

    public void SaveBoundLicense(
        string token, string deviceId, string publicKey, DateTimeOffset lastCheckedUtc)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 65536
            || string.IsNullOrWhiteSpace(deviceId) || deviceId.Length > 128
            || string.IsNullOrWhiteSpace(publicKey) || publicKey.Length > 1024)
            throw new ArgumentException("Neispravna licenca.");

        lock (BoundLicenseSync)
        {
            var license = new StoredLicense
            {
                Token = token,
                DeviceId = deviceId,
                PublicKey = publicKey,
                LastCheckedUtc = lastCheckedUtc,
                StatusToken = null
            };

            Save("license.dat", JsonSerializer.Serialize(license));
        }
    }

    public StoredLicense? LoadBoundLicense()
    {
        lock (BoundLicenseSync)
        {
            string? json = Load("license.dat");

            return json is null
                ? null
                : JsonSerializer.Deserialize<StoredLicense>(json);
        }
    }

    public bool TrySaveServerStatus(
        string statusToken, string expectedToken, string expectedDeviceId, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(statusToken) || statusToken.Length > 65536)
            throw new ArgumentException("Neispravna potvrda statusa licence.", nameof(statusToken));

        lock (BoundLicenseSync)
        {
            StoredLicense? stored = LoadBoundLicense();

            if (stored is null
                || !string.Equals(stored.Token, expectedToken, StringComparison.Ordinal)
                || !string.Equals(stored.DeviceId, expectedDeviceId, StringComparison.Ordinal))
                return false;

            stored.StatusToken = statusToken;

            if (utcNow > stored.LastCheckedUtc)
                stored.LastCheckedUtc = utcNow;

            Save("license.dat", JsonSerializer.Serialize(stored));
            return true;
        }
    }

    public void UpdateLastChecked(DateTimeOffset utcNow)
    {
        lock (BoundLicenseSync)
        {
            StoredLicense? stored = LoadBoundLicense();

            if (stored is null || utcNow <= stored.LastCheckedUtc)
                return;

            stored.LastCheckedUtc = utcNow;
            Save("license.dat", JsonSerializer.Serialize(stored));
        }
    }

    public void SavePendingTrialPurchase(PendingTrialPurchase purchase)
    {
        ArgumentNullException.ThrowIfNull(purchase);
        ValidatePendingTrialPurchase(purchase);

        Save("trial-purchase.dat", JsonSerializer.Serialize(purchase));
    }

    public PendingTrialPurchase? LoadPendingTrialPurchase()
    {
        string? json = Load("trial-purchase.dat");

        if (json is null)
            return null;

        PendingTrialPurchase purchase = JsonSerializer.Deserialize<PendingTrialPurchase>(json)
            ?? throw new InvalidDataException("Podaci započete kupovine nisu ispravni.");

        ValidatePendingTrialPurchase(purchase);
        return purchase;
    }

    public void ClearPendingTrialPurchase()
    {
        File.Delete(Path.Combine(_directory, "trial-purchase.dat"));
    }

    private static void ValidatePendingTrialPurchase(PendingTrialPurchase purchase)
    {
        if (!Guid.TryParseExact(purchase.LicenseId, "D", out _)
            || !Regex.IsMatch(purchase.RequestToken ?? string.Empty, @"\A[a-f0-9]{32}\z")
            || purchase.PlanId < 1 || purchase.Quantity is < 1 or > 10
            || purchase.Renewal is not ("subscription" or "one_time")
            || (purchase.TransactionId is not null
                && !Regex.IsMatch(purchase.TransactionId, @"\Atxn_[a-z0-9]{26}\z")))
            throw new InvalidDataException("Podaci započete kupovine nisu ispravni.");
    }

    private void Save(string filename, string value)
    {
        string path = Path.Combine(_directory, filename);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] plain = Encoding.UTF8.GetBytes(value);

        try
        {
            byte[] protectedBytes = ProtectedData.Protect(
                plain, Entropy, DataProtectionScope.CurrentUser);

            try
            {
                File.WriteAllBytes(temporary, protectedBytes);
                File.Move(temporary, path, true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private string? Load(string filename)
    {
        string path = Path.Combine(_directory, filename);

        if (!File.Exists(path))
            return null;

        byte[] encrypted = File.ReadAllBytes(path);
        byte[] plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);

        try
        {
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}