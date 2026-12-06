using Caupo.Data;
using System.Diagnostics;
using System.IO;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Services
{
    public static class AuditLogService
    {
        private static readonly object TechnicalLogSync = new();

        public static async Task WriteAsync(
            string dogadjaj,
            string? detalji = null,
            int? idRadnika = null,
            string? radnik = null,
            int? brojRacuna = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await using var db = new AppDbContext();

                var audit = new TblAuditLog
                {
                    Datum = DateTime.Now,
                    Dogadjaj = dogadjaj,
                    Detalji = detalji,
                    IdRadnika = idRadnika,
                    Radnik = radnik,
                    BrojRacuna = brojRacuna
                };

                await db.AuditLog.AddAsync(audit, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);

                Debug.WriteLine(
                    $"[AUDIT] {audit.Datum:yyyy-MM-dd HH:mm:ss} | " +
                    $"{audit.Dogadjaj} | Radnik={audit.Radnik} | " +
                    $"BrojRacuna={audit.BrojRacuna}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[AUDIT] Greška pri upisu audit loga: " + ex);
                throw;
            }
        }

        public static void WriteTechnical(string message, Exception? exception = null)
        {
            try
            {
                lock (TechnicalLogSync)
                {
                    DateTime now = DateTime.Now;
                    string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Caupo", "Logs");

                    Directory.CreateDirectory(directory);

                    string path = Path.Combine(directory, $"Caupo-{now:yyyy-MM-dd}.log");
                    string entry = $"{now:yyyy-MM-dd HH:mm:ss} {message}";

                    if (exception != null)
                        entry += $"{Environment.NewLine}{exception.GetType().FullName} (0x{exception.HResult:X8}){Environment.NewLine}{exception.StackTrace}";

                    File.AppendAllText(path, entry + Environment.NewLine + Environment.NewLine);

                    foreach (string file in Directory.EnumerateFiles(directory, "Caupo-????-??-??.log"))
                    {
                        if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-30))
                            File.Delete(file);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AUDIT] Greška pri upisu tehničkog loga: {ex.GetType().Name}");
            }
        }
    }
}