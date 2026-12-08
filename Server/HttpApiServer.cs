using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;

namespace Caupo.Server
{
    public sealed class HttpApiServer
    {
        private readonly int _port;
        private WebApplication? _app;
        private X509Certificate2? _certificate;

        private static MobileConnectionInfo? _connectionInfo;

        public sealed record MobileConnectionInfo(int Port, string Fingerprint);

        public static MobileConnectionInfo? ConnectionInfo => Volatile.Read(ref _connectionInfo);

        public HttpApiServer(int port)
        {
            _port = port;
        }

        // =====================================================
        // POKRETANJE HTTPS SERVERA
        // =====================================================

        public async Task StartAsync()
        {
            if (_app != null)
                return;

            X509Certificate2 certificate = LoadOrCreateCertificate();
            WebApplication? app = null;

            try
            {
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions
                {
                    Args = Array.Empty<string>(),
                    ContentRootPath = AppContext.BaseDirectory
                });

                builder.WebHost.ConfigureKestrel(options =>
                {
                    options.Listen(IPAddress.Any, _port, listenOptions => listenOptions.UseHttps(certificate));
                    options.AddServerHeader = false;
                });

                builder.Logging.ClearProviders();
                builder.Logging.AddDebug();
                builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

                builder.Services.AddMemoryCache();
                builder.Services.AddSingleton<LoginHandler>();

                builder.Services.AddSignalR();
                builder.Services.AddSingleton<MobileUpdatesService>();
                builder.Services.AddHostedService<MobileUpdatesService>(
                    services => services.GetRequiredService<MobileUpdatesService>());

                builder.Services.AddRateLimiter(options =>
                {
                    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

                    options.AddPolicy("login", context =>
                        RateLimitPartition.GetFixedWindowLimiter(
                            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                            _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = 3,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                                AutoReplenishment = true
                            }));
                });

                app = builder.Build();

                app.UseRateLimiter();

                app.MapGet("/api/v1/health", () => Results.Ok(new
                {
                    status = "OK",
                    service = "Caupo",
                    apiVersion = 1
                }));

                var loginHandler = app.Services.GetRequiredService<LoginHandler>();

                loginHandler.MapEndpoints(app);

                new ArtikliHandler(loginHandler).MapEndpoints(app);
                new ImageGetHandler(loginHandler).MapEndpoints(app);
                new ImagesBatchHandler(loginHandler).MapEndpoints(app);
                new OrdersHandler(loginHandler).MapEndpoints(app);
                new IzdajRacunHandler(loginHandler).MapEndpoints(app);
                new BlokHandler(loginHandler).MapEndpoints(app);

                app.MapHub<CaupoHub>("/hub");

                await app.StartAsync();

                _app = app;
                _certificate = certificate;

                string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);

                Volatile.Write(ref _connectionInfo, new MobileConnectionInfo(_port, fingerprint));

                Debug.WriteLine($"[HTTP SERVER] HTTPS server pokrenut na portu {_port}.");
                Debug.WriteLine($"[HTTP SERVER] Certifikat važi do {certificate.NotAfter:dd.MM.yyyy}.");
            }
            catch
            {
                Volatile.Write(ref _connectionInfo, null);

                _app = null;
                _certificate = null;

                try
                {
                    if (app != null)
                        await app.DisposeAsync();
                }
                finally
                {
                    certificate.Dispose();
                }

                throw;
            }
        }

        // =====================================================
        // ZAUSTAVLJANJE SERVERA
        // =====================================================

        public async Task StopAsync()
        {
            if (_app == null)
                return;

            var app = _app;
            var certificate = _certificate;

            _app = null;
            _certificate = null;

            Volatile.Write(ref _connectionInfo, null);

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await app.StopAsync(cts.Token);
            }
            finally
            {
                try
                {
                    await app.DisposeAsync();
                }
                finally
                {
                    certificate?.Dispose();
                    Debug.WriteLine("[HTTP SERVER] Zaustavljen.");
                }
            }
        }

        // =====================================================
        // TLS CERTIFIKAT
        // =====================================================

        private static string CertificatePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Caupo", "Mobile", "server-certificate.dat");

        private static X509Certificate2 LoadOrCreateCertificate()
        {
            string path = CertificatePath;

            if (File.Exists(path))
            {
                byte[] encrypted = File.ReadAllBytes(path);
                byte[] pfx = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);

                try
                {
                    var certificate = ImportCertificate(pfx);

                    if (!certificate.HasPrivateKey)
                    {
                        certificate.Dispose();
                        throw new CryptographicException("TLS certifikat nema privatni ključ.");
                    }

                    if (certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow)
                    {
                        certificate.Dispose();
                        throw new CryptographicException("TLS certifikat još nije važeći.");
                    }

                    if (certificate.NotAfter.ToUniversalTime() > DateTime.UtcNow)
                        return certificate;

                    certificate.Dispose();

                    Debug.WriteLine("[HTTPS] Postojeći certifikat je istekao.");
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(pfx);
                }
            }

            return CreateCertificate(path);
        }

        private static X509Certificate2 CreateCertificate(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            using var rsa = RSA.Create(2048);

            var request = new CertificateRequest(
                "CN=Caupo Mobile Server",
                rsa,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);

            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(false, false, 0, true));

            request.CertificateExtensions.Add(
                new X509KeyUsageExtension(
                    X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));

            request.CertificateExtensions.Add(
                new X509EnhancedKeyUsageExtension(
                    new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));

            var san = new SubjectAlternativeNameBuilder();

            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);

            request.CertificateExtensions.Add(san.Build());

            using var generated = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1),
                DateTimeOffset.UtcNow.AddYears(5));

            byte[] pfx = generated.Export(X509ContentType.Pfx);

            try
            {
                byte[] encrypted = ProtectedData.Protect(pfx, null, DataProtectionScope.CurrentUser);

                string tempPath = path + ".tmp";

                File.WriteAllBytes(tempPath, encrypted);
                File.Move(tempPath, path, true);

                Debug.WriteLine("[HTTPS] Kreiran novi lokalni TLS certifikat.");

                return ImportCertificate(pfx);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }

        private static X509Certificate2 ImportCertificate(byte[] pfx)
        {
            return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.UserKeySet);
        }
    }
}