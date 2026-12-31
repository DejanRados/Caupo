using Caupo.Data;
using Caupo.Models;
using Caupo.Server;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Services
{
    public static class OrdersService
    {
        private static readonly object LayoutInitializationGate = new();

        public static string LayoutPath
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Globals.CurrentDbPath))
                    throw new InvalidOperationException("Putanja baze podataka nije definisana.");

                string directory = Path.GetDirectoryName(Path.GetFullPath(Globals.CurrentDbPath))
                    ?? throw new InvalidOperationException("Folder baze podataka nije definisan.");

                return Path.Combine(directory, "buttons.json");
            }
        }

        public sealed class CanvasTabInfo
        {
            public string TabHeader { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public List<ButtonInfo> Buttons { get; set; } = new();
        }

        public sealed class ButtonInfo
        {
            public int ID { get; set; }
            public double X { get; set; }
            public double Y { get; set; }
            public double Width { get; set; }
            public double Height { get; set; }
            public string? Text { get; set; }
        }

        public sealed class OccupiedTableInfo
        {
            public int IdStola { get; init; }
            public string Sala { get; init; } = string.Empty;
            public string? KonobarId { get; init; }
            public string? Konobar { get; init; }
            public decimal Total { get; init; }
        }

        public enum OrderChangeStatus
        {
            Success,
            Invalid,
            NotFound,
            Forbidden,
            Conflict
        }

        public sealed record OrderChangeResult(OrderChangeStatus Status, string Message)
        {
            public bool Success => Status == OrderChangeStatus.Success;
        }

        // =====================================================
        // RASPORED SALA I STOLOVA
        // =====================================================

        public static List<CanvasTabInfo>? LoadLayout()
        {
            string filePath = LayoutPath;

            if (CashRegisterConfigurationService.IsMainCashRegister && !File.Exists(filePath))
            {
                lock (LayoutInitializationGate)
                {
                    if (!File.Exists(filePath))
                    {
                        string oldPath = Path.GetFullPath("buttons.json");
                        string tempPath = filePath + ".init.tmp";

                        try
                        {
                            if (File.Exists(oldPath))
                            {
                                File.Copy(oldPath, tempPath, true);
                                Debug.WriteLine($"[ORDERS] Kopiranje postojećeg rasporeda: {oldPath}");
                            }
                            else
                            {
                                var defaultLayout = new List<CanvasTabInfo>
                                {
                                    new CanvasTabInfo
                                    {
                                        TabHeader = "Sala 1",
                                        Name = $"sala_{Guid.NewGuid():N}",
                                        Buttons = []
                                    }
                                };

                                string json = JsonSerializer.Serialize(defaultLayout,
                                    new JsonSerializerOptions { WriteIndented = true });

                                File.WriteAllText(tempPath, json);
                            }

                            File.Move(tempPath, filePath);

                            Debug.WriteLine($"[ORDERS] Zajednički raspored spremljen: {filePath}");

                            _ = MobileUpdatesService.NotifyLayoutChangedAsync();
                        }
                        finally
                        {
                            if (File.Exists(tempPath))
                                File.Delete(tempPath);
                        }
                    }
                }
            }

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

                return JsonSerializer.Deserialize<List<CanvasTabInfo>>(stream) ?? [];
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        public static ButtonInfo? FindTable(string sala, int idStola)
        {
            return LoadLayout()?.FirstOrDefault(x => x.Name == sala)?.Buttons?.FirstOrDefault(b => b.ID == idStola);
        }

        public static bool TableExists(string sala, int idStola)
        {
            return FindTable(sala, idStola) != null;
        }

        // =====================================================
        // ZAUZETOST STOLOVA
        // =====================================================

        public static async Task<List<OccupiedTableInfo>> LoadOccupiedTablesAsync(CancellationToken cancellationToken = default)
        {
            await using var db = new AppDbContext();

            var stavke = await db.NarudzbeStavke.AsNoTracking()
                .Where(x => x.IdNarudzbe != null && !string.IsNullOrEmpty(x.Sala))
                .ToListAsync(cancellationToken);

            if (stavke.Count == 0)
                return [];

            var radnici = await db.Radnici.AsNoTracking()
                .ToDictionaryAsync(r => r.IdRadnika, r => r.Radnik, cancellationToken);

            return stavke
                .GroupBy(x => new { IdStola = x.IdNarudzbe!.Value, Sala = x.Sala! })
                .Select(g =>
                {
                    string? konobarId = g.Select(x => x.Konobar).FirstOrDefault(x => !string.IsNullOrEmpty(x));
                    string? konobar = null;

                    if (int.TryParse(konobarId, out int idRadnika))
                        radnici.TryGetValue(idRadnika, out konobar);

                    return new OccupiedTableInfo
                    {
                        IdStola = g.Key.IdStola,
                        Sala = g.Key.Sala,
                        KonobarId = konobarId,
                        Konobar = konobar,
                        Total = g.Sum(x => (x.UnitPrice ?? 0m) * (x.Quantity ?? 0m))
                    };
                })
                .ToList();
        }

        public static bool BelongsToOtherWaiter(IEnumerable<TblNarudzbeStavke> stavke, int idRadnika)
        {
            string konobarId = idRadnika.ToString();

            return stavke.Any(x => !string.IsNullOrWhiteSpace(x.Konobar) && x.Konobar != konobarId);
        }

        // =====================================================
        // UČITAVANJE NARUDŽBE
        // =====================================================

        public static async Task<List<TblNarudzbeStavke>> LoadOrderAsync(string sala, int idStola, CancellationToken cancellationToken = default)
        {
            await using var db = new AppDbContext();

            return await db.NarudzbeStavke.AsNoTracking()
                .Where(x => x.IdNarudzbe == idStola && x.Sala == sala)
                .OrderBy(x => x.Tura)
                .ThenBy(x => x.IdStavke)
                .ToListAsync(cancellationToken);
        }

        // =====================================================
        // SPREMANJE NOVE TURE
        // =====================================================

        public static async Task<int?> SaveNewRoundAsync(int idStola, string sala, int idRadnika, List<RacunStavka> stavke)
        {
            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync();

            if (!await db.Radnici.AnyAsync(x => x.IdRadnika == idRadnika && x.Aktivan))
                return null;

            var postojeceStavke = await db.NarudzbeStavke.AsNoTracking()
                .Where(x => x.IdNarudzbe == idStola && x.Sala == sala)
                .ToListAsync();

            if (BelongsToOtherWaiter(postojeceStavke, idRadnika))
                return null;

            int novaTura = (postojeceStavke.Max(x => x.Tura) ?? 0) + 1;
            string konobarId = idRadnika.ToString();

            foreach (var item in stavke)
            {
                db.NarudzbeStavke.Add(new TblNarudzbeStavke
                {
                    Name = item.Name,
                    Label = item.PoreskaStopa?.ToString() ?? "",
                    UnitPrice = item.UnitPrice,
                    Quantity = item.Quantity,
                    BrojRacuna = item.BrojRacuna,
                    Sifra = item.Sifra,
                    Proizvod = item.Proizvod,
                    Koktel = item.Koktel,
                    JedinicaMjere = item.JedinicaMjere,
                    Naziv = item.Naziv,
                    Tura = novaTura,
                    Konobar = konobarId,
                    IdNarudzbe = idStola,
                    Sala = sala
                });
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            _ = MobileUpdatesService.NotifyOrdersChangedAsync(new MobileUpdatesService.OrderTableKey(sala, idStola));

            Debug.WriteLine($"[ORDER] Nova runda spremljena. Sto={idStola}, Sala={sala}, Tura={novaTura}, Stavki={stavke.Count}, Konobar={konobarId}");

            DatabaseBackupService.StartBackup(Globals.CurrentDbPath);

            return novaTura;
        }

        // =====================================================
        // ŠTAMPANJE BLOKOVA NOVE TURE
        // =====================================================

        public static async Task PrintNewRoundAsync(List<RacunStavka> stavke, int idStola, string? imeStola, string? konobar)
        {
            var kuhinjaStavke = stavke.Where(item => item.Proizvod == 1).ToList();
            var sankStavke = stavke.Where(item => item.Proizvod == 0).ToList();
            var errors = new List<string>();

            if (kuhinjaStavke.Count > 0)
            {
                try
                {
                    var printer = new BlokPrinter(kuhinjaStavke, "Kuhinja", idStola.ToString(), imeStola ?? "", konobar);
                    await printer.Print();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[ORDER] Greška kuhinjskog bloka: " + ex);
                    errors.Add($"Kuhinja: {ex.Message}");
                }
            }

            if (sankStavke.Count > 0)
            {
                try
                {
                    var printer = new BlokPrinter(sankStavke, "Sank", idStola.ToString(), imeStola ?? "", konobar);
                    await printer.Print();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[ORDER] Greška bloka za šank: " + ex);
                    errors.Add($"Šank: {ex.Message}");
                }
            }

            if (errors.Count > 0)
                throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        // =====================================================
        // PREMJEŠTANJE I SPAJANJE STOLOVA
        // =====================================================

        public static Task<OrderChangeResult> ChangeTableAsync(
            string sourceSala, int sourceIdStola, string targetSala, int targetIdStola,
            int idRadnika, bool merge, int? targetWaiterId = null, string? targetPin = null,
            CancellationToken cancellationToken = default) =>
            ChangeTableCoreAsync(sourceSala, sourceIdStola, targetSala, targetIdStola, idRadnika,
                merge, targetWaiterId, targetPin, null, null, cancellationToken);

        internal static string OrderSnapshot(IEnumerable<TblNarudzbeStavke> stavke) =>
            JsonSerializer.Serialize(stavke.OrderBy(x => x.IdStavke));

        internal static Task<OrderChangeResult> MergeApprovedAsync(
            string sourceSala, int sourceIdStola, string targetSala, int targetIdStola,
            int sourceWaiterId, int approvingWaiterId, string sourceSnapshot, string targetSnapshot,
            CancellationToken cancellationToken = default) =>
            ChangeTableCoreAsync(sourceSala, sourceIdStola, targetSala, targetIdStola, sourceWaiterId,
                true, approvingWaiterId, null, sourceSnapshot, targetSnapshot, cancellationToken);

        private static async Task<OrderChangeResult> ChangeTableCoreAsync(
            string sourceSala, int sourceIdStola, string targetSala, int targetIdStola,
            int idRadnika, bool merge, int? targetWaiterId, string? targetPin,
            string? approvedSourceSnapshot, string? approvedTargetSnapshot, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sourceSala) || string.IsNullOrWhiteSpace(targetSala))
                return new(OrderChangeStatus.Invalid, "Nije odabrana sala.");

            if (sourceIdStola == targetIdStola && sourceSala == targetSala)
                return new(OrderChangeStatus.Invalid, "Odaberite drugi sto.");

            if (!TableExists(sourceSala, sourceIdStola) || !TableExists(targetSala, targetIdStola))
                return new(OrderChangeStatus.NotFound, "Odabrani sto ne postoji.");

            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            if (!await db.Radnici.AnyAsync(x => x.Aktivan && x.IdRadnika == idRadnika, cancellationToken))
                return new(OrderChangeStatus.Forbidden, "Konobar više nije dostupan.");

            var sourceStavke = await db.NarudzbeStavke
                .Where(x => x.IdNarudzbe == sourceIdStola && x.Sala == sourceSala)
                .ToListAsync(cancellationToken);

            if (sourceStavke.Count == 0)
                return new(OrderChangeStatus.NotFound, "Narudžba više ne postoji.");

            if (BelongsToOtherWaiter(sourceStavke, idRadnika))
                return new(OrderChangeStatus.Forbidden, "Narudžba ne pripada Vama.");

            var targetStavke = await db.NarudzbeStavke
                .Where(x => x.IdNarudzbe == targetIdStola && x.Sala == targetSala)
                .ToListAsync(cancellationToken);

            string? noviKonobar = null;

            if (merge)
            {
                if (targetStavke.Count == 0)
                    return new(OrderChangeStatus.Conflict, "Odabrani sto više nema otvorenu narudžbu.");

                if (!targetWaiterId.HasValue)
                    return new(OrderChangeStatus.Invalid, "Nije odabran konobar ciljnog stola.");

                noviKonobar = targetWaiterId.Value.ToString();

                if (targetStavke.Any(x => x.Konobar != noviKonobar))
                    return new(OrderChangeStatus.Conflict, "Konobar ciljnog stola je u međuvremenu promijenjen.");

                if (!await db.Radnici.AnyAsync(x => x.Aktivan && x.IdRadnika == targetWaiterId.Value, cancellationToken))
                    return new(OrderChangeStatus.NotFound, "Konobar ciljnog stola više nije dostupan.");

                if (approvedSourceSnapshot != null && approvedTargetSnapshot != null)
                {
                    if (sourceStavke.Any(x => x.Konobar != idRadnika.ToString()) ||
                        OrderSnapshot(sourceStavke) != approvedSourceSnapshot ||
                        OrderSnapshot(targetStavke) != approvedTargetSnapshot)
                        return new(OrderChangeStatus.Conflict, "Narudžbe su u međuvremenu promijenjene. Pošaljite novi zahtjev.");
                }
                else if (targetWaiterId.Value != idRadnika)
                {
                    if (string.IsNullOrWhiteSpace(targetPin))
                        return new(OrderChangeStatus.Forbidden, "Unesite PIN konobara ciljnog stola.");

                    string pin = targetPin.Trim();

                    bool valid = await db.Radnici.AnyAsync(x =>
                        x.Aktivan && x.IdRadnika == targetWaiterId.Value && x.Lozinka == pin, cancellationToken);

                    if (!valid)
                        return new(OrderChangeStatus.Forbidden, "Pogrešan PIN konobara ciljnog stola.");
                }
            }
            else if (targetStavke.Count > 0)
            {
                return new(OrderChangeStatus.Conflict, "Odabrani sto je u međuvremenu zauzet.");
            }

            foreach (var stavka in sourceStavke)
            {
                stavka.IdNarudzbe = targetIdStola;
                stavka.Sala = targetSala;

                if (merge)
                    stavka.Konobar = noviKonobar;
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            _ = MobileUpdatesService.NotifyOrdersChangedAsync(
                new MobileUpdatesService.OrderTableKey(sourceSala, sourceIdStola),
                new MobileUpdatesService.OrderTableKey(targetSala, targetIdStola));

            DatabaseBackupService.StartBackup(Globals.CurrentDbPath);

            Debug.WriteLine($"[ORDER] {(merge ? "MERGE" : "MOVE")}: {sourceSala}/{sourceIdStola} -> {targetSala}/{targetIdStola}, Konobar={idRadnika}");

            return new(OrderChangeStatus.Success,
                merge ? "Narudžbe su uspješno spojene." : "Narudžba je uspješno prebačena.");
        }

        // =====================================================
        // PROMJENA KONOBARA
        // =====================================================

        public static Task<OrderChangeResult> ChangeWaiterAsync(
            string sala, int idStola, int idRadnika, int targetWaiterId, string? targetPin,
            CancellationToken cancellationToken = default) =>
            ChangeWaiterCoreAsync(sala, idStola, idRadnika, targetWaiterId, targetPin, null, cancellationToken);

        internal static Task<OrderChangeResult> ChangeWaiterApprovedAsync(
            string sala, int idStola, int sourceWaiterId, int approvingWaiterId, string sourceSnapshot,
            CancellationToken cancellationToken = default) =>
            ChangeWaiterCoreAsync(sala, idStola, sourceWaiterId, approvingWaiterId, null, sourceSnapshot, cancellationToken);

        private static async Task<OrderChangeResult> ChangeWaiterCoreAsync(
            string sala, int idStola, int idRadnika, int targetWaiterId, string? targetPin,
            string? approvedSnapshot, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(sala) || !TableExists(sala, idStola))
                return new(OrderChangeStatus.NotFound, "Odabrani sto ne postoji.");

            if (targetWaiterId == idRadnika)
                return new(OrderChangeStatus.Invalid, "Odaberite drugog konobara.");

            if (approvedSnapshot == null && string.IsNullOrWhiteSpace(targetPin))
                return new(OrderChangeStatus.Invalid, "Unesite PIN konobara.");

            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            if (!await db.Radnici.AnyAsync(x => x.Aktivan && x.IdRadnika == idRadnika, cancellationToken))
                return new(OrderChangeStatus.Forbidden, "Konobar više nije dostupan.");

            var stavke = await db.NarudzbeStavke
                .Where(x => x.IdNarudzbe == idStola && x.Sala == sala)
                .ToListAsync(cancellationToken);

            if (stavke.Count == 0)
                return new(OrderChangeStatus.NotFound, "Narudžba više ne postoji.");

            if (BelongsToOtherWaiter(stavke, idRadnika))
                return new(OrderChangeStatus.Forbidden, "Narudžba ne pripada Vama.");

            if (approvedSnapshot != null &&
                (stavke.Any(x => x.Konobar != idRadnika.ToString()) || OrderSnapshot(stavke) != approvedSnapshot))
                return new(OrderChangeStatus.Conflict, "Narudžba je u međuvremenu promijenjena. Pošaljite novi zahtjev.");

            var targetQuery = db.Radnici.AsNoTracking()
                .Where(x => x.Aktivan && x.IdRadnika == targetWaiterId);

            if (approvedSnapshot == null)
            {
                string pin = targetPin!.Trim();
                targetQuery = targetQuery.Where(x => x.Lozinka == pin);
            }

            var targetWaiter = await targetQuery.Select(x => new { x.IdRadnika, x.Radnik }).FirstOrDefaultAsync(cancellationToken);

            if (targetWaiter == null)
                return new(OrderChangeStatus.Forbidden, approvedSnapshot == null ? "Pogrešan PIN konobara." : "Konobar više nije dostupan.");

            string targetId = targetWaiter.IdRadnika.ToString();

            foreach (var stavka in stavke)
                stavka.Konobar = targetId;

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            _ = MobileUpdatesService.NotifyOrdersChangedAsync(new MobileUpdatesService.OrderTableKey(sala, idStola));

            DatabaseBackupService.StartBackup(Globals.CurrentDbPath);

            Debug.WriteLine($"[ORDER] CHANGE WAITER: {sala}/{idStola}, {idRadnika} -> {targetWaiterId}");

            return new(OrderChangeStatus.Success, $"Narudžba je uspješno prebačena konobaru {targetWaiter.Radnik}.");
        }
    }
}