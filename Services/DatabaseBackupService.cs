using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.IO;

namespace Caupo.Services
{
    public static class DatabaseBackupService
    {
        private const int LockWaitAttempts = 3;
        private const int LockWaitDelayMs = 100;

        public static void StartBackup(string dbPath)
        {
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                Debug.WriteLine("[DB BACKUP] Putanja baze nije definisana.");
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await BackupNowAsync(dbPath);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[DB BACKUP] Pozadinski backup nije uspio: {ex}");
                }
            });
        }

        private static async Task<bool> BackupNowAsync(string dbPath, CancellationToken cancellationToken = default)
        {
            if (!File.Exists(dbPath))
            {
                Debug.WriteLine($"[DB BACKUP] Baza ne postoji: {dbPath}");
                return false;
            }

            string databaseDirectory = Path.GetDirectoryName(dbPath) ?? throw new InvalidOperationException("Nije moguće odrediti direktorij baze.");
            string lastFile = Path.Combine(databaseDirectory, "sysFormWPF_backup_last.db");
            string previousFile = Path.Combine(databaseDirectory, "sysFormWPF_backup_previous.db");
            string lockFile = Path.Combine(databaseDirectory, "sysFormWPF_backup.lock");
            string tempFile = Path.Combine(databaseDirectory, $"sysFormWPF_backup_{Guid.NewGuid():N}.tmp");

            FileStream? lockStream = null;

            try
            {
                lockStream = await AcquireLockAsync(lockFile, cancellationToken);

                if (lockStream == null)
                {
                    Debug.WriteLine("[DB BACKUP] Druga kasa trenutno pravi backup ili izvršava restore.");
                    return false;
                }

                Debug.WriteLine($"[DB BACKUP] Backup pokrenut. Source: {dbPath}");

                var sourceConnectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = dbPath,
                    Mode = SqliteOpenMode.ReadWrite,
                    DefaultTimeout = 10,
                    Pooling = false
                };

                await using (var source = new SqliteConnection(sourceConnectionString.ToString()))
                {
                    await source.OpenAsync(cancellationToken);

                    await using var command = source.CreateCommand();
                    command.CommandText = "VACUUM INTO $backupFile;";
                    command.Parameters.AddWithValue("$backupFile", tempFile);

                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                if (!await CheckBackupAsync(tempFile, cancellationToken))
                {
                    Debug.WriteLine("[DB BACKUP] Novi backup nije prošao quick_check.");
                    return false;
                }

                if (File.Exists(lastFile))
                    File.Copy(lastFile, previousFile, true);

                File.Move(tempFile, lastFile, true);

                Debug.WriteLine($"[DB BACKUP] Backup uspješno završen: {lastFile}");
                return true;
            }
            catch (OperationCanceledException)
            {
                Debug.WriteLine("[DB BACKUP] Backup je otkazan.");
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DB BACKUP] Backup nije uspio: {ex}");
                return false;
            }
            finally
            {
                TryDeleteFile(tempFile);

                if (lockStream != null)
                    await lockStream.DisposeAsync();
            }
        }

        public static async Task<bool> RestoreLatestBackupAsync(string dbPath, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
                return false;

            string databaseDirectory = Path.GetDirectoryName(dbPath) ?? throw new InvalidOperationException("Nije moguće odrediti direktorij baze.");
            string lastFile = Path.Combine(databaseDirectory, "sysFormWPF_backup_last.db");
            string previousFile = Path.Combine(databaseDirectory, "sysFormWPF_backup_previous.db");
            string lockFile = Path.Combine(databaseDirectory, "sysFormWPF_backup.lock");

            FileStream? lockStream = null;

            try
            {
                lockStream = await AcquireLockAsync(lockFile, cancellationToken);

                if (lockStream == null)
                {
                    Debug.WriteLine("[DB RESTORE] Backup ili restore je već u toku.");
                    return false;
                }

                // Restore se izvršava isključivo ako je oštećenje potvrđeno.
                bool? integrity = await CheckDatabaseAsync(dbPath, true, cancellationToken);

                if (integrity == true)
                {
                    Debug.WriteLine("[DB RESTORE] Aktivna baza je ispravna. Restore nije potreban.");
                    return false;
                }

                if (integrity == null)
                {
                    Debug.WriteLine("[DB RESTORE] Integritet aktivne baze nije moguće utvrditi. Restore nije dozvoljen.");
                    return false;
                }

                Debug.WriteLine("[DB RESTORE] Utvrđeno je oštećenje aktivne baze.");

                string? backupFile = null;

                if (File.Exists(lastFile) && await CheckDatabaseAsync(lastFile, true, cancellationToken) == true)
                    backupFile = lastFile;
                else if (File.Exists(previousFile) && await CheckDatabaseAsync(previousFile, true, cancellationToken) == true)
                    backupFile = previousFile;

                if (backupFile == null)
                {
                    Debug.WriteLine("[DB RESTORE] Nije pronađen ispravan backup.");
                    return false;
                }

                SqliteConnection.ClearAllPools();

                // Ekskluzivan pristup sprečava druge procese da koriste
                // datoteku baze tokom oporavka.
                await using var databaseStream = new FileStream(dbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

                // Ne smijemo prepisati bazu ako postoje SQLite datoteke
                // koje mogu sadržavati podatke potrebne za recovery.
                if (File.Exists(dbPath + "-journal") ||
                    File.Exists(dbPath + "-wal") ||
                    File.Exists(dbPath + "-shm"))
                {
                    Debug.WriteLine("[DB RESTORE] Pronađene su SQLite recovery datoteke. Automatski restore nije dozvoljen.");
                    return false;
                }

                string damagedFile = Path.Combine(databaseDirectory,
                    $"sysFormWPF_damaged_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.db");

                // Sačuvaj originalnu bazu prije bilo kakve izmjene.
                try
                {
                    await using var damagedStream = new FileStream(damagedFile, FileMode.CreateNew, FileAccess.Write, FileShare.None);

                    databaseStream.Position = 0;
                    await databaseStream.CopyToAsync(damagedStream, cancellationToken);
                    damagedStream.Flush(true);
                }
                catch
                {
                    TryDeleteFile(damagedFile);
                    throw;
                }

                // Ponovna provjera kopije napravljene pod ekskluzivnim
                // pristupom sprečava restore baze čije se stanje u međuvremenu promijenilo.
                bool? confirmedIntegrity = await CheckDatabaseAsync(damagedFile, true, cancellationToken);

                if (confirmedIntegrity != false)
                {
                    if (confirmedIntegrity == true)
                        TryDeleteFile(damagedFile);

                    Debug.WriteLine("[DB RESTORE] Oštećenje baze nije ponovo potvrđeno. Restore nije izvršen.");
                    return false;
                }

                Debug.WriteLine($"[DB RESTORE] Originalna baza sačuvana: {damagedFile}");

                await using var backupStream = new FileStream(backupFile, FileMode.Open, FileAccess.Read, FileShare.Read);

                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    // Nakon početka prepisivanja restore se ne prekida
                    // cancellation tokenom.
                    await ReplaceDatabaseContentsAsync(databaseStream, backupStream);
                }
                catch (Exception restoreException)
                {
                    Debug.WriteLine($"[DB RESTORE] Upis backupa nije uspio: {restoreException}");

                    // Ako vraćanje backupa ne uspije, pokušaj vratiti
                    // originalni sadržaj iz sačuvane kopije.
                    try
                    {
                        await using var originalStream = new FileStream(damagedFile, FileMode.Open, FileAccess.Read, FileShare.Read);
                        await ReplaceDatabaseContentsAsync(databaseStream, originalStream);

                        Debug.WriteLine("[DB RESTORE] Originalni sadržaj baze vraćen.");
                    }
                    catch (Exception rollbackException)
                    {
                        Debug.WriteLine($"[DB RESTORE] Vraćanje originalnog sadržaja nije uspjelo: {rollbackException}");
                        Debug.WriteLine($"[DB RESTORE] Originalna baza i dalje je sačuvana u: {damagedFile}");
                    }

                    return false;
                }

                Debug.WriteLine($"[DB RESTORE] Baza uspješno vraćena iz: {backupFile}");
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DB RESTORE] Restore nije izvršen: {ex}");
                return false;
            }
            finally
            {
                if (lockStream != null)
                    await lockStream.DisposeAsync();
            }
        }

        private static async Task ReplaceDatabaseContentsAsync(FileStream destination, FileStream source)
        {
            destination.Position = 0;
            source.Position = 0;

            await source.CopyToAsync(destination, CancellationToken.None);

            destination.SetLength(destination.Position);
            destination.Flush(true);
        }

        private static async Task<FileStream?> AcquireLockAsync(string lockFile, CancellationToken cancellationToken)
        {
            for (int attempt = 1; attempt <= LockWaitAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    return new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    if (attempt == LockWaitAttempts)
                        return null;

                    await Task.Delay(LockWaitDelayMs, cancellationToken);
                }
            }

            return null;
        }

        private static async Task<bool> CheckBackupAsync(string databasePath, CancellationToken cancellationToken = default)
        {
            return await CheckDatabaseAsync(databasePath, false, cancellationToken) == true;
        }

        /// <summary>
        /// true  = baza je ispravna
        /// false = oštećenje baze je utvrđeno
        /// null  = integritet baze nije moguće utvrditi
        /// </summary>
        private static async Task<bool?> CheckDatabaseAsync(string databasePath, bool fullCheck, CancellationToken cancellationToken)
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                DefaultTimeout = 10,
                Pooling = false
            };

            try
            {
                await using var connection = new SqliteConnection(connectionString.ToString());
                await connection.OpenAsync(cancellationToken);

                await using var command = connection.CreateCommand();
                command.CommandText = fullCheck ? "PRAGMA integrity_check;" : "PRAGMA quick_check;";

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                bool hasResult = false;

                while (await reader.ReadAsync(cancellationToken))
                {
                    hasResult = true;

                    string result = reader.GetString(0);

                    if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.WriteLine($"[DB INTEGRITY] {databasePath}: {result}");
                        return false;
                    }
                }

                return hasResult ? true : null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
            {
                Debug.WriteLine($"[DB INTEGRITY] Oštećena ili neispravna SQLite baza: {databasePath}. {ex.Message}");
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DB INTEGRITY] Provjera nije moguća: {databasePath}. {ex.Message}");
                return null;
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DB BACKUP] Nije moguće obrisati {path}: {ex.Message}");
            }
        }
    }
}