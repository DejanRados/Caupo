using Caupo.Data;
using Caupo.Fiscal.Common;
using Caupo.Models;
using Caupo.Services;
using Microsoft.EntityFrameworkCore;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using static Caupo.Data.DatabaseTables;

namespace Caupo.ViewModels
{
    public class OrderViewModel : INotifyPropertyChanged
    {
        private readonly Dictionary<int, List<TblNarudzbeStavke>> _loadedGroups = new();
        private bool _receiptNeedsReview;

        internal int? AuthorizedOwnerId { get; set; }

        #region PROPERTIES

        private ObservableCollection<RacunStavka> _stavkeRacuna = new();

        public ObservableCollection<RacunStavka> StavkeRacuna
        {
            get => _stavkeRacuna;
            set
            {
                _stavkeRacuna = value;
                OnPropertyChanged(nameof(StavkeRacuna));
            }
        }

        private ObservableCollection<TblNarudzbeStavke> _narudzbeStavke = new();

        public ObservableCollection<TblNarudzbeStavke> NarudzbeStavke
        {
            get => _narudzbeStavke;
            set
            {
                _narudzbeStavke = value;
                OnPropertyChanged(nameof(NarudzbeStavke));
            }
        }

        private TblNarudzbeStavke? _selectedStavka;

        public TblNarudzbeStavke? SelectedStavka
        {
            get => _selectedStavka;
            set
            {
                _selectedStavka = value;
                OnPropertyChanged(nameof(SelectedStavka));
            }
        }

        private TblNarudzbeStavke? _selectedStavkaRacunGost;

        public TblNarudzbeStavke? SelectedStavkaRacunGost
        {
            get => _selectedStavkaRacunGost;
            set
            {
                _selectedStavkaRacunGost = value;
                OnPropertyChanged(nameof(SelectedStavkaRacunGost));
            }
        }

        private ObservableCollection<TblNarudzbeStavke> _gostRacunStavke = new();

        public ObservableCollection<TblNarudzbeStavke> GostRacunStavke
        {
            get => _gostRacunStavke;
            set
            {
                _gostRacunStavke = value;
                OnPropertyChanged(nameof(GostRacunStavke));
            }
        }

        private int? _idStola;

        public int? IdStola
        {
            get => _idStola;
            set
            {
                if (_idStola == value) return;
                _idStola = value;
                OnPropertyChanged(nameof(IdStola));
            }
        }

        private string? _imeStola;

        public string? ImeStola
        {
            get => _imeStola;
            set
            {
                if (_imeStola == value) return;
                _imeStola = value;
                OnPropertyChanged(nameof(ImeStola));
            }
        }

        private string? _sala;

        public string? Sala
        {
            get => _sala;
            set
            {
                if (_sala == value) return;
                _sala = value;
                OnPropertyChanged(nameof(Sala));
            }
        }

        private decimal? _totalSum;

        public decimal? TotalSum
        {
            get => _totalSum;
            set
            {
                if (_totalSum == value) return;
                _totalSum = value;
                OnPropertyChanged(nameof(TotalSum));
            }
        }

        private decimal? _totalSumGostRacun;

        public decimal? TotalSumGostRacun
        {
            get => _totalSumGostRacun;
            set
            {
                if (_totalSumGostRacun == value) return;
                _totalSumGostRacun = value;
                OnPropertyChanged(nameof(TotalSumGostRacun));
            }
        }

        private ObservableCollection<TblKupci> _kupci = new();

        public ObservableCollection<TblKupci> Kupci
        {
            get => _kupci;
            set
            {
                _kupci = value;
                OnPropertyChanged(nameof(Kupci));
            }
        }

        private TblKupci? _selectedKupac;

        public TblKupci? SelectedKupac
        {
            get => _selectedKupac;
            set
            {
                _selectedKupac = value;
                OnPropertyChanged(nameof(SelectedKupac));
            }
        }

        #endregion

        #region CONSTRUCTOR

        public OrderViewModel(int? idStola, string? imeStola, string? sala, ObservableCollection<RacunStavka> stavkeRacuna)
        {
            _idStola = idStola;
            _imeStola = imeStola;
            _sala = sala;

            StavkeRacuna = stavkeRacuna;
            NarudzbeStavke = new ObservableCollection<TblNarudzbeStavke>();
            GostRacunStavke = new ObservableCollection<TblNarudzbeStavke>();
            Kupci = new ObservableCollection<TblKupci>();
        }

        #endregion

        #region INITIALIZE

        public async Task<Exception?> InitializeAsync()
        {
            Debug.WriteLine($"[ORDER] Otvaranje stola: Id={IdStola}, Sala={Sala}, Naziv={ImeStola}");

            Exception? printException = await ProcessNewRoundAsync();

            await ReloadNarudzbeStavkeAsync();
            await LoadKupciAsync();

            UpdateTotalSum();

            return printException;
        }

        #endregion

        #region KUPCI

        public async Task LoadKupciAsync()
        {
            try
            {
                await using var db = new AppDbContext();

                var kupci = await db.Kupci.AsNoTracking()
                    .Where(k => k.Kupac != null && k.Kupac != "")
                    .OrderBy(k => k.Kupac)
                    .ToListAsync();

                Kupci = new ObservableCollection<TblKupci>(kupci);

                SelectedKupac = Kupci.FirstOrDefault(k =>
                    string.Equals(k.Kupac?.Trim(), "Gradjani", StringComparison.OrdinalIgnoreCase))
                    ?? Kupci.FirstOrDefault();

                Debug.WriteLine($"[ORDER] Kupci učitani: {Kupci.Count}");
                Debug.WriteLine($"[ORDER] Default kupac: {SelectedKupac?.Kupac ?? "(nema)"}");
            }
            catch (Exception ex)
            {
                SelectedKupac = null;
                Debug.WriteLine("[ORDER] LoadKupciAsync: " + ex);
            }
        }

        #endregion

        #region PONOVI BLOK

        public async Task PonoviSankBlokAsync()
        {
            await using var db = new AppDbContext();

            string sto = IdStola?.ToString() ?? "0";

            var blok = await db.Sank.AsNoTracking()
                .Where(x => x.Sto == sto)
                .OrderByDescending(x => x.IdSanka)
                .FirstOrDefaultAsync();

            if (blok == null)
                throw new InvalidOperationException("Za ovaj sto ne postoji blok za šank.");

            var stavke = await db.SankStavke.AsNoTracking()
                .Where(x => x.IdSanka == blok.IdSanka)
                .OrderBy(x => x.IdStavke)
                .ToListAsync();

            if (stavke.Count == 0)
                throw new InvalidOperationException($"Blok ŠANK {blok.IdSanka} nema spremljenih stavki.");

            var printer = BlokPrinter.FromSankBlock(blok, stavke);
            printer.Reprint();

            Debug.WriteLine($"[ORDER] Ponovljen ŠANK blok {blok.IdSanka}, Sto={sto}");
        }

        public async Task PonoviKuhinjaBlokAsync()
        {
            await using var db = new AppDbContext();

            string sto = IdStola?.ToString() ?? "0";

            var blok = await db.Kuhinja.AsNoTracking()
                .Where(x => x.Sto == sto)
                .OrderByDescending(x => x.IdKuhinje)
                .FirstOrDefaultAsync();

            if (blok == null)
                throw new InvalidOperationException("Za ovaj sto ne postoji blok za kuhinju.");

            var stavke = await db.KuhinjaStavke.AsNoTracking()
                .Where(x => x.IdKuhinje == blok.IdKuhinje)
                .OrderBy(x => x.IdStavke)
                .ToListAsync();

            if (stavke.Count == 0)
                throw new InvalidOperationException($"Blok KUHINJA {blok.IdKuhinje} nema spremljenih stavki.");

            var printer = BlokPrinter.FromKuhinjaBlock(blok, stavke);
            printer.Reprint();

            Debug.WriteLine($"[ORDER] Ponovljen KUHINJA blok {blok.IdKuhinje}, Sto={sto}");
        }

        #endregion

        #region UKUPNO

        public void UpdateTotalSum()
        {
            TotalSum = Math.Round(NarudzbeStavke.Sum(item => item.TotalAmount ?? 0m), 2);
            TotalSumGostRacun = Math.Round(GostRacunStavke.Sum(item => item.TotalAmount ?? 0m), 2);
        }

        #endregion

        #region GOST RACUN

        public void PrebaciStavku(TblNarudzbeStavke stavka, decimal kolicina)
        {
            if (stavka == null || kolicina <= 0) return;

            SelectedStavka = stavka;

            decimal dostupnaKolicina = stavka.Quantity ?? 0m;

            if (kolicina > dostupnaKolicina)
                kolicina = dostupnaKolicina;

            if (kolicina <= 0) return;

            var existingItem = GostRacunStavke.FirstOrDefault(s => s.IdStavke == stavka.IdStavke);

            if (existingItem != null)
            {
                existingItem.Quantity = (existingItem.Quantity ?? 0m) + kolicina;
            }
            else
            {
                GostRacunStavke.Add(CopyOrderLine(stavka, kolicina));
            }

            stavka.Quantity = dostupnaKolicina - kolicina;

            if ((stavka.Quantity ?? 0m) <= 0m)
                NarudzbeStavke.Remove(stavka);

            UpdateTotalSum();
        }

        public void VratiStavku(TblNarudzbeStavke stavka, decimal kolicina)
        {
            if (stavka == null || kolicina <= 0) return;

            decimal dostupnaKolicina = stavka.Quantity ?? 0m;

            if (kolicina > dostupnaKolicina)
                kolicina = dostupnaKolicina;

            if (kolicina <= 0) return;

            var existingItem = NarudzbeStavke.FirstOrDefault(s => s.IdStavke == stavka.IdStavke);

            if (existingItem != null)
            {
                existingItem.Quantity = (existingItem.Quantity ?? 0m) + kolicina;
            }
            else
            {
                NarudzbeStavke.Add(CopyOrderLine(stavka, kolicina));

                NarudzbeStavke = new ObservableCollection<TblNarudzbeStavke>(
                    NarudzbeStavke.OrderBy(x => x.Tura).ThenBy(x => x.IdStavke));
            }

            stavka.Quantity = dostupnaKolicina - kolicina;

            if ((stavka.Quantity ?? 0m) <= 0m)
                GostRacunStavke.Remove(stavka);

            UpdateTotalSum();
        }

        private static TblNarudzbeStavke CopyOrderLine(TblNarudzbeStavke stavka, decimal kolicina)
        {
            return new TblNarudzbeStavke
            {
                IdStavke = stavka.IdStavke,
                Name = stavka.Name,
                Label = stavka.Label,
                UnitPrice = stavka.UnitPrice,
                Quantity = kolicina,
                BrojRacuna = stavka.BrojRacuna,
                Sifra = stavka.Sifra,
                Proizvod = stavka.Proizvod,
                Koktel = stavka.Koktel,
                JedinicaMjere = stavka.JedinicaMjere,
                Naziv = stavka.Naziv,
                Tura = stavka.Tura,
                Konobar = stavka.Konobar,
                IdNarudzbe = stavka.IdNarudzbe,
                Sala = stavka.Sala
            };
        }

        #endregion

        #region NOVA RUNDA

        private async Task<Exception?> ProcessNewRoundAsync()
        {
            if (StavkeRacuna.Count == 0) return null;

            if (!IdStola.HasValue)
                throw new InvalidOperationException("Nije definisan sto za novu rundu.");

            if (string.IsNullOrWhiteSpace(Sala))
                throw new InvalidOperationException("Nije definisana sala za novu rundu.");

            var konobar = Globals.ulogovaniKorisnik
                ?? throw new InvalidOperationException("Konobar nije prijavljen.");

            int idStola = IdStola.Value;
            string sala = Sala;
            string? imeStola = ImeStola;

            var noveStavke = StavkeRacuna.ToList();

            int? tura;

            try
            {
                tura = await FiscalDatabaseRetry.ExecuteAsync<int?>(() =>
                    OrdersService.SaveNewRoundAsync(idStola, sala, konobar.IdRadnika, noveStavke));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ORDER] DB upis nije uspio ni nakon 3 pokušaja: " + ex);

                bool restored = await DatabaseBackupService.RestoreLatestBackupAsync(Globals.CurrentDbPath);

                if (!restored)
                {
                    throw new InvalidOperationException(
                        "Narudžbu nije moguće spremiti, a automatski restore backupa baze nije uspio.", ex);
                }

                try
                {
                    tura = await OrdersService.SaveNewRoundAsync(idStola, sala, konobar.IdRadnika, noveStavke);

                    Debug.WriteLine("[ORDER] Baza vraćena iz backupa.");
                }
                catch (Exception retryEx)
                {
                    Debug.WriteLine("[ORDER] DB upis nije uspio ni nakon restorea: " + retryEx);

                    throw new InvalidOperationException(
                        "Baza je vraćena iz backupa, ali narudžbu i dalje nije moguće spremiti.", retryEx);
                }
            }

            if (!tura.HasValue)
            {
                await using var db = new AppDbContext();

                bool aktivan = await db.Radnici.AnyAsync(x =>
                    x.IdRadnika == konobar.IdRadnika && x.Aktivan);

                throw new InvalidOperationException(aktivan
                    ? "Odabrani sto je zauzeo drugi konobar."
                    : "Konobar više nije aktivan.");
            }

            StavkeRacuna.Clear();

            try
            {
                await OrdersService.PrintNewRoundAsync(noveStavke, idStola, imeStola, konobar.Radnik);
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[ORDER] Narudžba je spremljena, ali je došlo do greške pri obradi bloka: " + ex);
                return ex;
            }
        }

        #endregion

        #region LOAD ORDER

        private async Task ReloadNarudzbeStavkeAsync()
        {
            if (!IdStola.HasValue || string.IsNullOrWhiteSpace(Sala))
                throw new InvalidOperationException("Nije definisan sto ili sala.");

            var podaci = await OrdersService.LoadOrderAsync(Sala, IdStola.Value);

            var groupedData = podaci.GroupBy(x => new
            {
                x.Tura,
                x.Sifra,
                x.Naziv,
                x.Name,
                x.UnitPrice,
                x.Label,
                x.Proizvod,
                x.Koktel,
                x.JedinicaMjere
            })
            .Select(g => g.OrderBy(x => x.IdStavke).ToList())
            .ToList();

            _loadedGroups.Clear();
            NarudzbeStavke.Clear();

            foreach (var grupa in groupedData.OrderBy(g => g[0].Tura).ThenBy(g => g[0].IdStavke))
            {
                var prvaStavka = grupa[0];

                _loadedGroups.Add(prvaStavka.IdStavke, grupa);

                var prikazanaStavka = CopyOrderLine(
                    prvaStavka, grupa.Sum(x => x.Quantity ?? 0m));

                NarudzbeStavke.Add(prikazanaStavka);
            }
        }

        #endregion

        #region RECEIPT ITEMS

        private List<ReceiptService.OrderReceiptItem> BuildReceiptItems(bool gostRacun)
        {
            var odabraneStavke = gostRacun ? GostRacunStavke : NarudzbeStavke;

            var rezultat = new List<ReceiptService.OrderReceiptItem>();

            foreach (var stavka in odabraneStavke)
            {
                decimal preostalo = stavka.Quantity ?? 0m;

                if (preostalo <= 0m) continue;

                if (!_loadedGroups.TryGetValue(stavka.IdStavke, out var grupa))
                    throw new FiscalException("Narudžba je promijenjena. Ponovo otvorite sto.");

                foreach (var dbStavka in grupa)
                {
                    if (preostalo <= 0m) break;

                    decimal originalQuantity = dbStavka.Quantity ?? 0m;

                    if (originalQuantity <= 0m) continue;

                    if (!dbStavka.UnitPrice.HasValue)
                        throw new FiscalException("Stavka narudžbe nema definisanu cijenu.");

                    decimal quantity = Math.Min(preostalo, originalQuantity);

                    rezultat.Add(new ReceiptService.OrderReceiptItem(
                        dbStavka.IdStavke,
                        quantity,
                        originalQuantity,
                        dbStavka.UnitPrice.Value));

                    preostalo -= quantity;
                }

                if (preostalo > 0m)
                    throw new FiscalException("Odabrana količina nije dostupna.");
            }

            return rezultat;
        }

        #endregion

        #region FISCALIZATION

        public async Task<FiscalResult> IzdajRacunAsync(int nacinPlacanja, bool gostRacun)
        {
            if (_receiptNeedsReview)
                return FiscalResult.Failed("Provjerite prethodni račun na glavnoj kasi prije ponovnog izdavanja.");

            if (!IdStola.HasValue || string.IsNullOrWhiteSpace(Sala))
                return FiscalResult.Failed("Nije definisan sto ili sala.");

            var radnik = Globals.ulogovaniKorisnik;

            if (radnik == null)
                return FiscalResult.Failed("Konobar nije prijavljen.");

            int idStola = IdStola.Value;
            string sala = Sala;

            var kupac = SelectedKupac;
            int ownerId = AuthorizedOwnerId ?? radnik.IdRadnika;

            List<ReceiptService.OrderReceiptItem> items;

            try
            {
                items = BuildReceiptItems(gostRacun);
            }
            catch (Exception ex)
            {
                return FiscalResult.Failed(ex.Message);
            }

            if (items.Count == 0)
                return FiscalResult.Failed("Nema stavki za izdavanje računa.");

            await ReceiptService.FiscalGate.WaitAsync();

            try
            {
                ReceiptService.PreparedOrderReceipt prepared;

                try
                {
                    prepared = await ReceiptService.PrepareOrderReceiptAsync(
                        sala, idStola, ownerId, kupac?.IdKupca,
                        nacinPlacanja, !gostRacun, items);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[ORDER FISKALNI] Priprema računa: " + ex);
                    return FiscalResult.Failed(ex.Message);
                }

                FiscalRequest request = ownerId == radnik.IdRadnika
                    ? prepared.Request
                    : new FiscalRequest
                    {
                        Items = prepared.Request.Items,
                        Buyer = prepared.Request.Buyer,
                        Cashier = new FiscalCashier
                        {
                            Id = radnik.IdRadnika,
                            Name = radnik.Radnik,
                            IdentificationNumber = radnik.IB
                        },
                        PaymentType = prepared.Request.PaymentType,
                        TotalAmount = prepared.Request.TotalAmount,
                        InvoiceType = prepared.Request.InvoiceType,
                        TransactionType = prepared.Request.TransactionType
                    };

                FiscalResult result = await ReceiptService.IssueAsync(request);

                if (result.FiscalizationStatus == FiscalizationStatus.Unknown)
                {
                    _receiptNeedsReview = true;
                    return result;
                }

                if (!ReceiptService.CanFinalizeOrder(result))
                    return result;

                try
                {
                    await ReceiptService.FinalizeOrderAsync(prepared, result);
                }
                catch (Exception ex)
                {
                    _receiptNeedsReview = true;

                    AuditLogService.WriteTechnical(
                        "[ORDER] Račun je izdan, ali završetak narudžbe nije potvrđen.", ex);

                    throw new InvalidOperationException(
                        "Račun je izdan, ali narudžba nije pravilno zatvorena. Provjerite račun prije ponovnog izdavanja.", ex);
                }

                return result;
            }
            finally
            {
                ReceiptService.FiscalGate.Release();
            }
        }

        #endregion

        #region FINALIZE ORDER

        public async Task ZavrsiGostRacunAsync()
        {
            GostRacunStavke.Clear();
            StavkeRacuna.Clear();

            SelectedStavka = null;
            SelectedStavkaRacunGost = null;

            try
            {
                await ReloadNarudzbeStavkeAsync();

                UpdateTotalSum();
            }
            catch (Exception ex)
            {
                _receiptNeedsReview = true;

                Debug.WriteLine("[ORDER] Račun je izdan, ali osvježavanje narudžbe nije uspjelo: " + ex);

                throw new InvalidOperationException(
                    "Račun je izdan. Ponovo otvorite sto radi osvježavanja narudžbe.", ex);
            }
        }

        public Task ZavrsiCijeliRacunAsync()
        {
            StavkeRacuna.Clear();
            GostRacunStavke.Clear();
            NarudzbeStavke.Clear();

            _loadedGroups.Clear();

            SelectedStavka = null;
            SelectedStavkaRacunGost = null;

            UpdateTotalSum();

            return Task.CompletedTask;
        }

        #endregion

        #region PROPERTY CHANGED

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        #endregion
    }
}