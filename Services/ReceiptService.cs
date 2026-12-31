using Caupo.Data;
using Caupo.Fiscal;
using Caupo.Fiscal.Common;
using Caupo.Models;
using Caupo.Properties;
using Caupo.Server;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Services
{
    public static class ReceiptService
    {
        internal static readonly SemaphoreSlim FiscalGate = new(1, 1);

        public sealed record DirectReceiptItem(int IdArtikla, decimal Quantity, decimal ExpectedUnitPrice, string? Note);
        public sealed record OrderReceiptItem(int IdStavke, decimal Quantity, decimal ExpectedQuantity, decimal ExpectedUnitPrice);
        public sealed record OrderReceiptLine(int IdStavke, decimal Quantity, decimal OriginalQuantity, decimal UnitPrice);

        public sealed record PreparedOrderReceipt(string Sala, int IdStola, int IdRadnika,
            bool FullReceipt, IReadOnlyList<OrderReceiptLine> Lines, FiscalRequest Request);

        // =====================================================
        // ZAJEDNIČKI FISKALNI ZAHTJEV
        // =====================================================

        public static FiscalRequest CreateRequest(IReadOnlyList<RacunStavka> stavke, TblRadnici radnik,
            TblKupci? kupac, int nacinPlacanja)
        {
            if (stavke.Count == 0)
                throw new FiscalException("Račun nema stavki.");

            if (stavke.Any(x => !x.Quantity.HasValue || x.Quantity.Value <= 0m ||
                !x.UnitPrice.HasValue || x.UnitPrice.Value < 0m))
                throw new FiscalException("Račun sadrži neispravnu količinu ili cijenu.");

            FiscalPaymentType paymentType = nacinPlacanja switch
            {
                0 => FiscalPaymentType.Cash,
                1 => FiscalPaymentType.Card,
                2 => FiscalPaymentType.Check,
                3 => FiscalPaymentType.WireTransfer,
                _ => throw new FiscalException("Odaberite ispravan način plaćanja.")
            };

            FiscalBuyer? buyer = kupac == null ? null : new FiscalBuyer
            {
                Name = kupac.Kupac,
                TaxId = kupac.JIB,
                VatId = kupac.PDV,
                Address = kupac.Adresa,
                City = kupac.Mjesto,
                Jbkjs = kupac.JBKJS
            };

            return new FiscalRequest
            {
                Items = stavke,
                Buyer = buyer,
                Cashier = new FiscalCashier
                {
                    Id = radnik.IdRadnika,
                    Name = radnik.Radnik,
                    IdentificationNumber = radnik.IB
                },
                PaymentType = paymentType,
                TotalAmount = stavke.Sum(x => x.TotalAmount ?? 0m),
                InvoiceType = "Normal",
                TransactionType = "Sale"
            };
        }

        // =====================================================
        // PRIPREMA DIREKTNOG RAČUNA
        // =====================================================

        public static async Task<FiscalRequest> PrepareDirectReceiptAsync(
            int idRadnika, int? idKupca, int nacinPlacanja,
            IReadOnlyList<DirectReceiptItem> items, CancellationToken cancellationToken = default)
        {
            if (items.Count == 0)
                throw new FiscalException("Račun nema stavki.");

            if (items.Any(x => x == null || x.IdArtikla <= 0 || x.Quantity <= 0m))
                throw new FiscalException("Račun sadrži neispravne stavke.");

            await using var db = new AppDbContext();

            var radnik = await LoadWorkerAsync(db, idRadnika, cancellationToken);
            var kupac = await LoadBuyerAsync(db, idKupca, cancellationToken);

            int[] ids = items.Select(x => x.IdArtikla).Distinct().ToArray();

            var artikli = await db.Artikli.AsNoTracking()
                .Where(x => x.Aktivan && ids.Contains(x.IdArtikla))
                .ToDictionaryAsync(x => x.IdArtikla, cancellationToken);

            var stavke = new List<RacunStavka>();

            foreach (var item in items)
            {
                if (!artikli.TryGetValue(item.IdArtikla, out var artikl))
                    throw new FiscalException("Jedan od artikala više nije dostupan.");

                if (!artikl.Cijena.HasValue)
                    throw new FiscalException($"Artikl '{artikl.Artikl}' nema definisanu cijenu.");

                if (artikl.Cijena.Value != item.ExpectedUnitPrice)
                    throw new FiscalException($"Cijena artikla '{artikl.Artikl}' je promijenjena. Osvježite artikle.");

                stavke.Add(new RacunStavka
                {
                    ArtiklId = artikl.IdArtikla,
                    Name = artikl.Artikl,
                    Sifra = artikl.Sifra,
                    Naziv = artikl.ArtiklNormativ,
                    UnitPrice = artikl.Cijena,
                    Quantity = item.Quantity,
                    PoreskaStopa = artikl.PoreskaStopa,
                    PorezNaPotrosnju = artikl.PorezNaPotrosnju,
                    Proizvod = artikl.VrstaArtikla,
                    JedinicaMjere = artikl.JedinicaMjere,
                    Koktel = artikl.Koktel,
                    Note = item.Note
                });
            }

            return CreateRequest(stavke, radnik, kupac, nacinPlacanja);
        }

        // =====================================================
        // PRIPREMA RAČUNA IZ NARUDŽBE
        // =====================================================

        public static async Task<PreparedOrderReceipt> PrepareOrderReceiptAsync(
            string sala, int idStola, int idRadnika, int? idKupca,
            int nacinPlacanja, bool fullReceipt,
            IReadOnlyList<OrderReceiptItem> items, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(sala))
                throw new FiscalException("Nije odabrana sala.");

            if (!OrdersService.TableExists(sala, idStola))
                throw new FiscalException("Odabrani sto ne postoji.");

            if (items.Count == 0)
                throw new FiscalException("Nema odabranih stavki za račun.");

            if (items.Any(x => x == null || x.IdStavke <= 0 || x.Quantity <= 0m))
                throw new FiscalException("Odabrana je neispravna stavka ili količina.");

            if (items.Select(x => x.IdStavke).Distinct().Count() != items.Count)
                throw new FiscalException("Ista stavka narudžbe je odabrana više puta.");

            await using var db = new AppDbContext();

            var radnik = await LoadWorkerAsync(db, idRadnika, cancellationToken);
            var kupac = await LoadBuyerAsync(db, idKupca, cancellationToken);

            var narudzba = await db.NarudzbeStavke.AsNoTracking()
                .Where(x => x.Sala == sala && x.IdNarudzbe == idStola)
                .OrderBy(x => x.Tura)
                .ThenBy(x => x.IdStavke)
                .ToListAsync(cancellationToken);

            if (narudzba.Count == 0)
                throw new FiscalException("Narudžba više ne postoji.");

            if (OrdersService.BelongsToOtherWaiter(narudzba, idRadnika))
                throw new FiscalException("Narudžba ne pripada Vama.");

            if (fullReceipt && items.Count != narudzba.Count)
                throw new FiscalException("Narudžba je u međuvremenu promijenjena. Osvježite stanje stola.");

            var dbStavke = narudzba.ToDictionary(x => x.IdStavke);
            var odabraneStavke = new List<TblNarudzbeStavke>();
            var lines = new List<OrderReceiptLine>();

            foreach (var item in items)
            {
                if (!dbStavke.TryGetValue(item.IdStavke, out var stavka))
                    throw new FiscalException("Jedna od odabranih stavki više ne postoji.");

                if (!stavka.Quantity.HasValue || !stavka.UnitPrice.HasValue)
                    throw new FiscalException("Narudžba sadrži neispravnu količinu ili cijenu.");

                decimal originalQuantity = stavka.Quantity.Value;
                decimal unitPrice = stavka.UnitPrice.Value;

                if (originalQuantity != item.ExpectedQuantity || unitPrice != item.ExpectedUnitPrice)
                    throw new FiscalException("Narudžba je promijenjena. Osvježite stanje stola.");

                if (item.Quantity > originalQuantity)
                    throw new FiscalException("Odabrana količina je veća od raspoložive količine.");

                if (fullReceipt && item.Quantity != originalQuantity)
                    throw new FiscalException("Za cijeli račun moraju biti odabrane sve količine.");

                if (unitPrice < 0m)
                    throw new FiscalException("Narudžba sadrži neispravnu cijenu.");

                lines.Add(new OrderReceiptLine(stavka.IdStavke, item.Quantity, originalQuantity, unitPrice));

                stavka.Quantity = item.Quantity;
                odabraneStavke.Add(stavka);
            }

            var stavkeRacuna = await CreateOrderReceiptItemsAsync(db, odabraneStavke, cancellationToken);
            var request = CreateRequest(stavkeRacuna, radnik, kupac, nacinPlacanja);

            return new PreparedOrderReceipt(sala, idStola, idRadnika, fullReceipt, lines, request);
        }

        // =====================================================
        // PRETVARANJE STAVKI NARUDŽBE U STAVKE RAČUNA
        // =====================================================

        private static async Task<List<RacunStavka>> CreateOrderReceiptItemsAsync(
            AppDbContext db, List<TblNarudzbeStavke> stavke, CancellationToken cancellationToken)
        {
            if (stavke.Any(x => string.IsNullOrWhiteSpace(x.Sifra)))
                throw new FiscalException("Narudžba sadrži artikl bez šifre.");

            var sifre = stavke.Select(x => x.Sifra).Distinct().ToList();

            var artikli = await db.Artikli.AsNoTracking()
                .Where(x => sifre.Contains(x.Sifra))
                .ToDictionaryAsync(x => x.Sifra!, cancellationToken);

            var grupisaneStavke = stavke.GroupBy(x => new
            {
                x.Sifra,
                x.Name,
                x.UnitPrice,
                x.BrojRacuna,
                x.Naziv,
                x.Proizvod,
                x.Koktel,
                x.JedinicaMjere
            });

            var rezultat = new List<RacunStavka>();

            foreach (var grupa in grupisaneStavke)
            {
                if (!artikli.TryGetValue(grupa.Key.Sifra!, out var artikl))
                    throw new FiscalException($"Artikl '{grupa.Key.Name}' više ne postoji u šifarniku.");

                rezultat.Add(new RacunStavka
                {
                    ArtiklId = artikl.IdArtikla,
                    Name = grupa.Key.Name,
                    Sifra = grupa.Key.Sifra,
                    BrojRacuna = grupa.Key.BrojRacuna,
                    Naziv = grupa.Key.Naziv,
                    PoreskaStopa = artikl.PoreskaStopa,
                    PorezNaPotrosnju = artikl.PorezNaPotrosnju,
                    UnitPrice = grupa.Key.UnitPrice,
                    Proizvod = grupa.Key.Proizvod,
                    Koktel = grupa.Key.Koktel,
                    JedinicaMjere = grupa.Key.JedinicaMjere,
                    Quantity = grupa.Sum(x => x.Quantity ?? 0m)
                });
            }

            return rezultat;
        }

        // =====================================================
        // FISKALIZACIJA
        // =====================================================

        internal static async Task<FiscalResult> IssueAsync(FiscalRequest request)
        {
            IFiscalService fiscalService;

            try
            {
                if (request.Cashier.Id is not int idRadnika)
                    return FiscalResult.Failed("Konobar nije prijavljen.");

                await using (var db = new AppDbContext())
                {
                    if (!await db.Radnici.AnyAsync(x => x.IdRadnika == idRadnika && x.Aktivan))
                        return FiscalResult.Failed("Konobar više nije aktivan.");
                }

                fiscalService = FiscalServiceFactory.Create(Settings.Default.Country);
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[FISCAL] Fiskalni servis nije pokrenut.", ex);
                return FiscalResult.Failed(ex is FiscalException ? ex.Message : "Fiskalni servis nije dostupan.");
            }

            try
            {
                FiscalResult result = await fiscalService.IzdajRacunAsync(request);

                if (result.SavedToDatabase && request.Cashier.Id is int workerId)
                    _ = MobileUpdatesService.NotifyWaiterTurnoverChangedAsync(workerId);

                Debug.WriteLine($"[FISCAL] Success={result.Success}, Fiscalized={result.Fiscalized}, Saved={result.SavedToDatabase}, Printed={result.Printed}, FiscalNumber={result.FiscalNumber}");

                return result;
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[FISCAL] Neočekivana greška tokom izdavanja računa.", ex);

                return new FiscalResult
                {
                    Success = false,
                    FiscalizationStatus = FiscalizationStatus.Unknown,
                    ErrorMessage = "Status računa nije poznat. Provjerite račun prije ponovnog izdavanja."
                };
            }
        }

        public static bool CanFinalizeOrder(FiscalResult result)
        {
            return result.FiscalizationStatus != FiscalizationStatus.Unknown &&
                (result.Success || result.Fiscalized);
        }

        // =====================================================
        // ZAVRŠETAK NARUDŽBE
        // =====================================================

        internal static async Task FinalizeOrderAsync(PreparedOrderReceipt receipt, FiscalResult result)
        {
            if (!CanFinalizeOrder(result))
                throw new InvalidOperationException("Račun nije potvrđen za završetak narudžbe.");

            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync();

            int[] ids = receipt.Lines.Select(x => x.IdStavke).ToArray();

            var dbStavke = await db.NarudzbeStavke
                .Where(x => x.Sala == receipt.Sala && x.IdNarudzbe == receipt.IdStola && ids.Contains(x.IdStavke))
                .ToDictionaryAsync(x => x.IdStavke);

            foreach (var line in receipt.Lines)
            {
                if (!dbStavke.TryGetValue(line.IdStavke, out var stavka))
                    throw new InvalidOperationException("Naplaćena stavka više nije pronađena u narudžbi.");

                if (stavka.Konobar != receipt.IdRadnika.ToString())
                    throw new InvalidOperationException("Konobar narudžbe je promijenjen.");

                if (stavka.Quantity != line.OriginalQuantity || stavka.UnitPrice != line.UnitPrice)
                    throw new InvalidOperationException("Količina ili cijena naplaćene stavke je promijenjena.");

                decimal preostalo = line.OriginalQuantity - line.Quantity;

                if (preostalo < 0m)
                    throw new InvalidOperationException("Neispravna preostala količina.");

                if (preostalo == 0m)
                    db.NarudzbeStavke.Remove(stavka);
                else
                    stavka.Quantity = preostalo;
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            _ = MobileUpdatesService.NotifyOrdersChangedAsync(
                new MobileUpdatesService.OrderTableKey(receipt.Sala, receipt.IdStola));

            Debug.WriteLine($"[RECEIPT] Naplaćene stavke uklonjene. Sala={receipt.Sala}, Sto={receipt.IdStola}.");

            DatabaseBackupService.StartBackup(Globals.CurrentDbPath);
        }

        // =====================================================
        // BLOKOVI KOD DIREKTNE PRODAJE
        // =====================================================

        internal static async Task PrintDirectBlocksAsync(FiscalRequest request)
        {
            var kuhinjaStavke = request.Items.Where(x => x.Proizvod == 1).ToList();
            var sankStavke = request.Items.Where(x => x.Proizvod == 0).ToList();
            var errors = new List<string>();

            if (kuhinjaStavke.Count > 0)
            {
                try
                {
                    var printer = new BlokPrinter(kuhinjaStavke, "Kuhinja", "Kasa", "Kasa", request.Cashier.Name);
                    await printer.Print();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[RECEIPT] Greška kuhinjskog bloka: " + ex);
                    errors.Add($"Kuhinja: {ex.Message}");
                }
            }

            if (sankStavke.Count > 0)
            {
                try
                {
                    var printer = new BlokPrinter(sankStavke, "Sank", "Kasa", "Kasa", request.Cashier.Name);
                    await printer.Print();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[RECEIPT] Greška šank bloka: " + ex);
                    errors.Add($"Šank: {ex.Message}");
                }
            }

            if (errors.Count > 0)
                throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        // =====================================================
        // KONOBAR I KUPAC
        // =====================================================

        private static async Task<TblRadnici> LoadWorkerAsync(AppDbContext db, int idRadnika,
            CancellationToken cancellationToken)
        {
            var radnik = await db.Radnici.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Aktivan && x.IdRadnika == idRadnika, cancellationToken);

            return radnik ?? throw new FiscalException("Konobar više nije dostupan.");
        }

        private static async Task<TblKupci?> LoadBuyerAsync(AppDbContext db, int? idKupca,
            CancellationToken cancellationToken)
        {
            if (!idKupca.HasValue)
                return null;

            var kupac = await db.Kupci.AsNoTracking()
                .FirstOrDefaultAsync(x => x.IdKupca == idKupca.Value, cancellationToken);

            return kupac ?? throw new FiscalException("Odabrani kupac više nije dostupan.");
        }

        // =====================================================
        // UPOZORENJA NAKON FISKALIZACIJE
        // =====================================================

        public static string? BuildFiscalWarning(FiscalResult result)
        {
            var warnings = new List<string>();

            if (result.FiscalizationStatus == FiscalizationStatus.Unknown)
                warnings.Add("Status računa nije poznat. Nemojte ponovo izdavati isti račun prije provjere.");

            if (!result.Fiscalized)
                warnings.Add("Fiskalizacija računa nije potvrđena.");

            if (!result.SavedToDatabase)
                warnings.Add("Račun nije spremljen u lokalnu bazu.");

            if (!result.Printed)
                warnings.Add("Račun nije isprintan.");

            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                warnings.Add(result.ErrorMessage);

            return warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings.Distinct());
        }
    }
}