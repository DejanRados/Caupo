using Caupo.Data;
using Caupo.Models;
using Caupo.Properties;
using Caupo.Services;
using Caupo.Views;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Printing;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using SearchSuggestion = Caupo.UserControls.SearchSuggestion;
using static Caupo.Data.DatabaseTables;

namespace Caupo.ViewModels
{
    public partial class BuyersViewModel : INotifyPropertyChanged
    {
        public ObservableCollection<TblKupci> Buyers { get; set; } = new();
        public ObservableCollection<TblRacuni> Receipts { get; set; } = new();
        public ObservableCollection<TblRacunStavka> ReceiptItems { get; set; } = new();

        public ObservableCollection<KeyValuePair<TblFaktura, decimal>> Invoices { get; } = new();
        public ICollectionView ReceiptsView { get; }

        private readonly HashSet<int> _checkedReceiptIds = new();

        private bool _fakturisanjeUToku;

        public decimal UkupanPromet => ReceiptsView.OfType<TblRacuni>()
            .Where(x => !string.Equals(x.Reklamiran, "DA", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(x.TipRacuna, "Storno", StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Iznos ?? 0m);

        private DateTime? _odDatuma;

        public DateTime? OdDatuma
        {
            get => _odDatuma;
            set
            {
                if (_odDatuma == value)
                    return;

                _odDatuma = value;
                OnPropertyChanged();

                if (value.HasValue && DoDatuma.HasValue && value.Value.Date > DoDatuma.Value.Date)
                {
                    _doDatuma = value;
                    OnPropertyChanged(nameof(DoDatuma));
                }

                RefreshReceiptsView();
            }
        }

        private DateTime? _doDatuma;

        public DateTime? DoDatuma
        {
            get => _doDatuma;
            set
            {
                if (_doDatuma == value)
                    return;

                _doDatuma = value;
                OnPropertyChanged();

                if (value.HasValue && OdDatuma.HasValue && value.Value.Date < OdDatuma.Value.Date)
                {
                    _odDatuma = value;
                    OnPropertyChanged(nameof(OdDatuma));
                }

                RefreshReceiptsView();
            }
        }

        private TblRacuni? _selectedReceipt;

        public TblRacuni? SelectedReceipt
        {
            get => _selectedReceipt;
            set
            {
                if (_selectedReceipt == value)
                    return;

                _selectedReceipt = value;
                OnPropertyChanged();

                ReceiptItems.Clear();

                if (value != null)
                    _ = LoadReceiptItemsAsync(value);
            }
        }

        private TblKupci? _selectedBuyer;

        public TblKupci? SelectedBuyer
        {
            get => _selectedBuyer;
            set
            {
                if (_selectedBuyer == value)
                    return;

                _selectedBuyer = value;
                OnPropertyChanged();

                _checkedReceiptIds.Clear();
                SelectedReceipt = null;
                Receipts.Clear();
                ReceiptItems.Clear();
                Invoices.Clear();

                OnPropertyChanged(nameof(UkupanPromet));

                EditBuyerCommand.NotifyCanExecuteChanged();
                DeleteBuyerCommand.NotifyCanExecuteChanged();

                if (value != null)
                    _ = LoadReceiptsAsync(value);
            }
        }

        private TblFirma? _firma;

        public TblFirma? Firma
        {
            get => _firma;
            set
            {
                _firma = value;
                OnPropertyChanged();
            }
        }

        private ObservableCollection<TblKupci>? buyersFilter;

        public ObservableCollection<TblKupci>? BuyersFilter
        {
            get => buyersFilter;
            set
            {
                buyersFilter = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SearchSuggestions));
            }
        }

        public IEnumerable<SearchSuggestion> SearchSuggestions =>
            (BuyersFilter ?? Enumerable.Empty<TblKupci>())
            .Select(buyer => new SearchSuggestion
            {
                Title = buyer.Kupac ?? string.Empty,
                Subtitle = buyer.Mjesto ?? string.Empty,
                Detail = buyer.JIB ?? string.Empty,
                Item = buyer
            });

        public string? _searchText;

        public string? SearchText
        {
            get => _searchText;
            set
            {
                if (_searchText == value)
                    return;

                _searchText = value;
                OnPropertyChanged();
                FilterItems(value);
            }
        }

        public event Func<TblKupci?, TblKupci?>? OpenBuyerPopupRequested;
        public event Func<string, bool?>? ConfirmDeleteRequested;
        public event EventHandler<string?>? ErrorOccurred;

        // ============================================================
        // NAVIGACIJA
        // ============================================================

        public IRelayCommand FirstBuyerCommand { get; }
        public IRelayCommand PreviousBuyerCommand { get; }
        public IRelayCommand NextBuyerCommand { get; }
        public IRelayCommand LastBuyerCommand { get; }

        public BuyersViewModel()
        {
            FirstBuyerCommand = new RelayCommand(() => NavigateToBuyer(0));
            PreviousBuyerCommand = new RelayCommand(() => NavigateBuyer(-1));
            NextBuyerCommand = new RelayCommand(() => NavigateBuyer(1));
            LastBuyerCommand = new RelayCommand(() => NavigateToBuyer(-1));

            BuyersFilter = new ObservableCollection<TblKupci>();

            ReceiptsView = CollectionViewSource.GetDefaultView(Receipts);
            ReceiptsView.Filter = FilterReceipt;
        }

        private void NavigateToBuyer(int position)
        {
            if (BuyersFilter == null || BuyersFilter.Count == 0)
                return;

            SelectedBuyer = BuyersFilter[position == -1 ? BuyersFilter.Count - 1 : 0];
        }

        private void NavigateBuyer(int direction)
        {
            if (BuyersFilter == null || BuyersFilter.Count == 0)
                return;

            int index = SelectedBuyer == null ? -1 : BuyersFilter.IndexOf(SelectedBuyer);

            if (index < 0)
            {
                SelectedBuyer = direction > 0 ? BuyersFilter[0] : BuyersFilter[^1];
                return;
            }

            int next = index + direction;

            if (next >= 0 && next < BuyersFilter.Count)
                SelectedBuyer = BuyersFilter[next];
        }

        // ============================================================
        // DODAVANJE I UREĐIVANJE KUPACA
        // ============================================================

        [RelayCommand]
        private async Task AddBuyerAsync()
        {
            try
            {
                var novi = OpenBuyerPopupRequested?.Invoke(null);

                if (novi != null)
                    await SaveBuyerAsync(novi, null);
            }
            catch (Exception ex)
            {
                ShowError("Dodavanje kupca nije uspjelo.", ex);
            }
        }

        [RelayCommand(CanExecute = nameof(CanEditDelete))]
        private async Task EditBuyerAsync()
        {
            var selected = SelectedBuyer;

            if (selected == null || BuyerPopupViewModel.IsCitizen(selected.Kupac))
                return;

            try
            {
                var updated = OpenBuyerPopupRequested?.Invoke(selected);

                if (updated != null)
                    await SaveBuyerAsync(updated, selected);
            }
            catch (Exception ex)
            {
                ShowError("Izmjena kupca nije uspjela.", ex);
            }
        }

        private bool CanEditDelete()
        {
            return SelectedBuyer != null && !BuyerPopupViewModel.IsCitizen(SelectedBuyer.Kupac);
        }

        private async Task<bool> SaveBuyerAsync(TblKupci buyer, TblKupci? original)
        {
            string? error = BuyerPopupViewModel.Validate(buyer);

            if (error != null)
            {
                ShowMessage("PODACI KUPCA", error);
                return false;
            }

            using var db = new AppDbContext();

            string fiscalId = GetBuyerFiscalId(buyer);

            var existingBuyers = await db.Kupci.AsNoTracking()
                .Where(x => x.IdKupca != buyer.IdKupca)
                .ToListAsync();

            bool exists = existingBuyers.Any(x =>
                !BuyerPopupViewModel.IsCitizen(x.Kupac) &&
                string.Equals(GetBuyerFiscalId(x), fiscalId, StringComparison.Ordinal));

            if (exists)
            {
                ShowMessage("PODACI KUPCA", "Kupac sa istim poreskim identifikacionim brojem već postoji.");
                return false;
            }

            if (original != null &&
                !string.Equals(GetBuyerFiscalId(original), fiscalId, StringComparison.Ordinal) &&
                await GetBuyerReceipts(db, original).AnyAsync())
            {
                ShowMessage("PODACI KUPCA",
                    "Poreski identifikacioni broj nije moguće promijeniti jer postoje računi povezani sa kupcem.");
                return false;
            }

            if (original == null)
                db.Kupci.Add(buyer);
            else
                db.Kupci.Update(buyer);

            await db.SaveChangesAsync();

            if (original == null)
            {
                Buyers.Add(buyer);
            }
            else
            {
                var item = Buyers.FirstOrDefault(x => x.IdKupca == buyer.IdKupca);

                if (item != null)
                    Buyers[Buyers.IndexOf(item)] = buyer;
            }

            SearchText = string.Empty;
            FilterItems(SearchText);
            SelectedBuyer = buyer;

            return true;
        }

        // ============================================================
        // BRISANJE KUPCA
        // ============================================================

        [RelayCommand(CanExecute = nameof(CanEditDelete))]
        private async Task DeleteBuyerAsync()
        {
            var selected = SelectedBuyer;

            if (selected == null || BuyerPopupViewModel.IsCitizen(selected.Kupac))
                return;

            try
            {
                using var db = new AppDbContext();

                if (await GetBuyerReceipts(db, selected).AnyAsync())
                {
                    ShowMessage("BRISANJE NIJE DOZVOLJENO",
                        $"Kupac {selected.Kupac} se ne može obrisati jer postoje računi povezani s njim.");
                    return;
                }

                if (ConfirmDeleteRequested?.Invoke(selected.Kupac ?? string.Empty) != true)
                    return;

                var entity = await db.Kupci.FirstOrDefaultAsync(x => x.IdKupca == selected.IdKupca);

                if (entity == null)
                    return;

                db.Kupci.Remove(entity);
                await db.SaveChangesAsync();

                Buyers.Remove(selected);

                FilterItems(SearchText);
                SelectedBuyer = BuyersFilter?.FirstOrDefault();
            }
            catch (Exception ex)
            {
                ShowError("Brisanje kupca nije uspjelo.", ex);
            }
        }

        // ============================================================
        // UČITAVANJE PODATAKA
        // ============================================================

        public async Task InitializeAsync()
        {
            LoadFirma();
            await LoadBuyersAsync();
        }

        public async Task LoadBuyersAsync()
        {
            try
            {
                using var db = new AppDbContext();

                var buyers = await db.Kupci.AsNoTracking()
                    .OrderBy(x => x.Kupac)
                    .ToListAsync();

                int? selectedId = SelectedBuyer?.IdKupca;

                SelectedBuyer = null;
                Buyers.Clear();

                foreach (var buyer in buyers)
                    Buyers.Add(buyer);

                FilterItems(SearchText);

                SelectedBuyer = BuyersFilter?.FirstOrDefault(x => x.IdKupca == selectedId) ??
                                BuyersFilter?.FirstOrDefault();
            }
            catch (Exception ex)
            {
                ShowError("Učitavanje kupaca nije uspjelo.", ex);
            }
        }

        private void LoadFirma()
        {
            var settings = Settings.Default;

            Firma = new TblFirma
            {
                NazivFirme = settings.Firma,
                Adresa = settings.Adresa,
                Grad = settings.Mjesto,
                JIB = settings.JIB,
                PDV = settings.PDV,
                ZiroRacun = settings.ZR,
                Telefon = settings.Telefon,
                Email = settings.Email,
                KontaktOsoba = settings.KontaktOsoba,
                PostanskiBroj = settings.PostanskiBroj,
                DrzavaKod = settings.DrzavaKod
            };
        }

        // ============================================================
        // FISKALNA IDENTIFIKACIJA KUPCA
        // ============================================================

        public static string GetBuyerFiscalId(TblKupci kupac)
        {
            string id = kupac.JIB?.Trim() ?? string.Empty;

            if (BuyerPopupViewModel.IsCitizen(kupac.Kupac) || id.Length == 0)
                return string.Empty;

            if (Settings.Default.Country != "Srbija")
                return id;

            if (id.StartsWith("12:", StringComparison.Ordinal))
                return id;

            if (id.StartsWith("10:", StringComparison.Ordinal))
                id = id[3..];

            if (id.Contains(':'))
                return id;

            string jbkjs = kupac.JBKJS?.Trim() ?? string.Empty;

            return jbkjs.Length == 0 ? $"10:{id}" : $"12:{id}:{jbkjs}";
        }

        private static (string Where, SqliteParameter[] Parameters) GetBuyerReceiptFilter(TblKupci kupac)
        {
            if (BuyerPopupViewModel.IsCitizen(kupac.Kupac))
            {
                return (
                    "(r.KupacId IS NULL OR TRIM(r.KupacId) = '') " +
                    "AND TRIM(r.Kupac) COLLATE NOCASE IN ('Gradjani', 'Građani')",
                    Array.Empty<SqliteParameter>());
            }

            string fiscalId = GetBuyerFiscalId(kupac);

            if (string.IsNullOrWhiteSpace(fiscalId))
                return ("1 = 0", Array.Empty<SqliteParameter>());

            if (Settings.Default.Country == "Srbija" &&
                fiscalId.StartsWith("10:", StringComparison.Ordinal))
            {
                return (
                    "(TRIM(r.KupacId) = $fiscalId OR TRIM(r.KupacId) = $legacyId)",
                    new[]
                    {
                        new SqliteParameter("$fiscalId", fiscalId),
                        new SqliteParameter("$legacyId", fiscalId[3..])
                    });
            }

            return (
                "TRIM(r.KupacId) = $fiscalId",
                new[] { new SqliteParameter("$fiscalId", fiscalId) });
        }

        private static IQueryable<TblRacuni> GetBuyerReceipts(AppDbContext db, TblKupci kupac)
        {
            var filter = GetBuyerReceiptFilter(kupac);

            return db.Racuni
                .FromSqlRaw("SELECT r.* FROM tblRacuni r WHERE " + filter.Where, filter.Parameters)
                .AsNoTracking();
        }

        // ============================================================
        // RAČUNI KUPCA
        // ============================================================

        public async Task LoadReceiptsAsync(TblKupci kupac)
        {
            try
            {
                using var db = new AppDbContext();

                var receipts = await GetBuyerReceipts(db, kupac)
                    .OrderBy(r => r.BrojRacuna)
                    .Select(r => new TblRacuni
                    {
                        BrojRacuna = r.BrojRacuna,
                        Kupac = r.Kupac,
                        KupacId = r.KupacId,
                        KupacAdresa = r.KupacAdresa,
                        KupacMjesto = r.KupacMjesto,
                        KupacPDV = r.KupacPDV,
                        BrojFiskalnogRacuna = r.BrojFiskalnogRacuna,
                        Datum = r.Datum,
                        DatumFiskalnogDokumenta = r.DatumFiskalnogDokumenta,
                        NacinPlacanja = r.NacinPlacanja,
                        PorezNaPotrosnjuStopa = r.PorezNaPotrosnjuStopa,
                        Reklamiran = r.Reklamiran,
                        TipRacuna = r.TipRacuna,
                        Fiskalizovan = r.Fiskalizovan,
                        IdFakture = r.IdFakture,

                        RadnikName = db.Radnici
                            .Where(rad => rad.IdRadnika.ToString() == r.Radnik)
                            .Select(rad => rad.Radnik)
                            .FirstOrDefault() ?? string.Empty
                    })
                    .ToListAsync();

                await db.Database.OpenConnectionAsync();

                var connection = (SqliteConnection)db.Database.GetDbConnection();

                connection.CreateFunction<decimal?, decimal?, long>(
                    "caupo_line_cents",
                    (quantity, price) => checked((long)(
                        RacunStavka.CalculateTotalAmount(quantity ?? 0m, price ?? 0m) * 100m)),
                    isDeterministic: true);

                var filter = GetBuyerReceiptFilter(kupac);

                using var command = connection.CreateCommand();

                command.CommandText = @"
            SELECT r.BrojRacuna,
                   COALESCE(SUM(caupo_line_cents(s.Kolicina, s.Cijena)), 0)
            FROM tblRacuni r
            INNER JOIN tblRacunStavke s ON s.BrojRacuna = r.BrojRacuna
            WHERE " + filter.Where + @"
            GROUP BY r.BrojRacuna;";

                command.Parameters.AddRange(filter.Parameters);

                var totals = new Dictionary<int, decimal>();

                using (var reader = await command.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                        totals[reader.GetInt32(0)] = reader.GetInt64(1) / 100m;
                }

                foreach (var receipt in receipts)
                    receipt.Iznos = totals.GetValueOrDefault(receipt.BrojRacuna);

                string kupacId = GetBuyerFiscalId(kupac);

                var fakture = string.IsNullOrWhiteSpace(kupacId)
                    ? new List<TblFaktura>()
                    : await db.Set<TblFaktura>().AsNoTracking()
                        .Where(x => x.Kupac == kupacId)
                        .OrderByDescending(x => x.IdFakture)
                        .ToListAsync();

                var iznosiFaktura = receipts
                    .Where(x => x.IdFakture.HasValue)
                    .GroupBy(x => x.IdFakture!.Value)
                    .ToDictionary(x => x.Key, x => x.Sum(r => r.Iznos ?? 0m));

                if (!ReferenceEquals(SelectedBuyer, kupac))
                    return;

                _checkedReceiptIds.Clear();
                SelectedReceipt = null;
                Receipts.Clear();
                Invoices.Clear();

                foreach (var receipt in receipts)
                    Receipts.Add(receipt);

                foreach (var faktura in fakture)
                {
                    Invoices.Add(new KeyValuePair<TblFaktura, decimal>(
                        faktura, iznosiFaktura.GetValueOrDefault(faktura.IdFakture)));
                }

                OnPropertyChanged(nameof(UkupanPromet));

                SelectedReceipt = ReceiptsView.OfType<TblRacuni>().FirstOrDefault();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);

                if (!ReferenceEquals(SelectedBuyer, kupac))
                    return;

                _checkedReceiptIds.Clear();
                SelectedReceipt = null;
                Receipts.Clear();
                ReceiptItems.Clear();
                Invoices.Clear();

                OnPropertyChanged(nameof(UkupanPromet));

                ShowError("Greška pri učitavanju računa i faktura kupca.", ex);
            }
        }

        public async Task LoadReceiptItemsAsync(TblRacuni racun)
        {
            try
            {
                using var db = new AppDbContext();

                var items = await db.RacunStavka.AsNoTracking()
                    .Where(s => s.BrojRacuna == racun.BrojRacuna)
                    .OrderBy(s => s.IdStavke)
                    .ToListAsync();

                var poreskeStope = await db.PoreskeStope.AsNoTracking()
                    .ToDictionaryAsync(x => x.IdStope, x => x.Postotak);

                foreach (var item in items)
                {
                    item.PoreskaStopaPostotak =
                        item.PoreskaStopa.HasValue &&
                        poreskeStope.TryGetValue(item.PoreskaStopa.Value, out var postotak)
                            ? postotak : null;
                }

                if (!ReferenceEquals(SelectedReceipt, racun))
                    return;

                ReceiptItems.Clear();

                foreach (var item in items)
                    ReceiptItems.Add(item);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);

                if (!ReferenceEquals(SelectedReceipt, racun))
                    return;

                ReceiptItems.Clear();
                ShowError("Greška pri učitavanju stavki računa.", ex);
            }
        }

        public async Task<decimal> IznosRacuna(int brojRacuna)
        {
            using var db = new AppDbContext();

            var items = await db.RacunStavka.AsNoTracking()
                .Where(x => x.BrojRacuna == brojRacuna)
                .Select(x => new { x.Kolicina, x.Cijena })
                .ToListAsync();

            return items.Sum(x => RacunStavka.CalculateTotalAmount(
                x.Kolicina ?? 0m, x.Cijena ?? 0m));
        }

        // ============================================================
        // FILTRIRANJE RAČUNA PO PERIODU
        // ============================================================

        private bool FilterReceipt(object item)
        {
            if (item is not TblRacuni receipt)
                return false;

            DateTime datum = receipt.Datum.Date;

            return (!OdDatuma.HasValue || datum >= OdDatuma.Value.Date) &&
                   (!DoDatuma.HasValue || datum <= DoDatuma.Value.Date);
        }

        private void RefreshReceiptsView()
        {
            var visibleIds = Receipts.Where(x => FilterReceipt(x))
                .Select(x => x.BrojRacuna)
                .ToHashSet();

            _checkedReceiptIds.RemoveWhere(x => !visibleIds.Contains(x));

            ReceiptsView.Refresh();

            OnPropertyChanged(nameof(UkupanPromet));
        }

        public void ClearReceiptPeriod()
        {
            _odDatuma = null;
            _doDatuma = null;

            OnPropertyChanged(nameof(OdDatuma));
            OnPropertyChanged(nameof(DoDatuma));

            RefreshReceiptsView();
        }

        // ============================================================
        // OZNAČAVANJE RAČUNA
        // ============================================================

        public static bool CanInvoiceReceipt(TblRacuni? receipt)
        {
            if (receipt == null || receipt.IdFakture.HasValue)
                return false;

            if (string.IsNullOrWhiteSpace(receipt.KupacId) ||
                string.IsNullOrWhiteSpace(receipt.BrojFiskalnogRacuna))
                return false;

            if (receipt.IsReklamiran ||
                string.Equals(receipt.TipRacuna, "Storno", StringComparison.OrdinalIgnoreCase))
                return false;

            return string.Equals(receipt.Fiskalizovan, "DA", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(receipt.Fiskalizovan, "Fiscalized", StringComparison.OrdinalIgnoreCase);
        }

        public bool IsReceiptChecked(TblRacuni? receipt)
        {
            return receipt != null && _checkedReceiptIds.Contains(receipt.BrojRacuna);
        }

        public void SetReceiptChecked(TblRacuni? receipt, bool isChecked)
        {
            if (receipt == null)
                return;

            if (isChecked && CanInvoiceReceipt(receipt) && Receipts.Contains(receipt))
                _checkedReceiptIds.Add(receipt.BrojRacuna);
            else
                _checkedReceiptIds.Remove(receipt.BrojRacuna);
        }

        // ============================================================
        // KUPAC POPUP
        // ============================================================

        private async Task<bool> OpenKupacPopupAsync(TblKupci? kupac = null)
        {
            if (kupac != null && BuyerPopupViewModel.IsCitizen(kupac.Kupac))
                return false;

            var vm = new BuyerPopupViewModel(kupac);

            var window = new BuyerPopup
            {
                DataContext = vm,
                Owner = Application.Current.MainWindow
            };

            bool accepted = false;

            vm.CloseRequested += (_, result) =>
            {
                accepted = result;
                window.Close();
            };

            window.ShowDialog();

            if (!accepted)
                return false;

            try
            {
                return await SaveBuyerAsync(vm.Model, kupac);
            }
            catch (Exception ex)
            {
                ShowError("Spremanje kupca nije uspjelo.", ex);
                return false;
            }
        }

        private async Task DeleteSelectedBuyerAsync()
        {
            await DeleteBuyerAsync();
        }

        // ============================================================
        // PRETRAGA
        // ============================================================

        public void FilterItems(string? searchtext)
        {
            string search = searchtext?.Trim() ?? string.Empty;

            var filtered = Buyers.Where(x =>
                (x.Kupac ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (x.Adresa ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (x.Mjesto ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (x.JIB ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (x.PDV ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (x.JBKJS ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Kupac)
                .ToList();

            BuyersFilter = new ObservableCollection<TblKupci>(filtered);
        }

        // ============================================================
        // FAKTURISANJE
        // ============================================================

        public async Task FakturisiAsync(ImageSource? logo = null)
        {
            if (_fakturisanjeUToku)
                return;

            var kupac = SelectedBuyer;

            if (kupac == null || BuyerPopupViewModel.IsCitizen(kupac.Kupac))
            {
                ShowMessage("FAKTURISANJE", "Odaberite kupca.");
                return;
            }

            var oznaceniRacuni = ReceiptsView.OfType<TblRacuni>()
                .Where(x => _checkedReceiptIds.Contains(x.BrojRacuna))
                .ToList();

            if (oznaceniRacuni.Count == 0)
            {
                ShowMessage("FAKTURISANJE", "Označite račune koje želite fakturisati.");
                return;
            }

            if (oznaceniRacuni.Select(x => x.NacinPlacanja).Distinct().Count() != 1)
            {
                ShowMessage("FAKTURISANJE", "Na jednoj fakturi mogu biti samo računi sa istim načinom plaćanja.");
                return;
            }

            if (oznaceniRacuni.Select(x => (x.Datum.Year, x.Datum.Month)).Distinct().Count() != 1)
            {
                ShowMessage("FAKTURISANJE", "Na jednoj fakturi mogu biti samo računi iz istog kalendarskog mjeseca.");
                return;
            }

            int? idRadnika = Globals.ulogovaniKorisnik?.IdRadnika;

            if (!idRadnika.HasValue)
            {
                ShowMessage("FAKTURISANJE", "Radnik nije prijavljen.");
                return;
            }

            string kupacId = GetBuyerFiscalId(kupac);

            if (string.IsNullOrWhiteSpace(kupacId) || Firma == null)
            {
                ShowMessage("FAKTURISANJE", "Provjerite podatke firme i kupca.");
                return;
            }

            _fakturisanjeUToku = true;

            int spremljenaFaktura = 0;

            try
            {
                FlowDocument document;

                int[] brojeviRacuna = oznaceniRacuni.Select(x => x.BrojRacuna).ToArray();

                await using (var db = new AppDbContext())
                {
                    await using var transaction = await db.Database.BeginTransactionAsync();

                    var racuni = await GetBuyerReceipts(db, kupac)
                        .Where(x => brojeviRacuna.Contains(x.BrojRacuna))
                        .OrderBy(x => x.BrojRacuna)
                        .ToListAsync();

                    if (racuni.Count != brojeviRacuna.Length || racuni.Any(x => !CanInvoiceReceipt(x)))
                    {
                        ShowMessage("FAKTURISANJE", "Neki od označenih računa više nisu dostupni za fakturisanje.");
                        return;
                    }

                    if (racuni.Select(x => x.NacinPlacanja).Distinct().Count() != 1)
                    {
                        ShowMessage("FAKTURISANJE", "Na jednoj fakturi mogu biti samo računi sa istim načinom plaćanja.");
                        return;
                    }

                    if (racuni.Select(x => (x.Datum.Year, x.Datum.Month)).Distinct().Count() != 1)
                    {
                        ShowMessage("FAKTURISANJE", "Na jednoj fakturi mogu biti samo računi iz istog kalendarskog mjeseca.");
                        return;
                    }

                    var stavke = await LoadInvoiceItemsAsync(db, racuni);

                    var faktura = new TblFaktura
                    {
                        Datum = DateTime.Now,
                        Kupac = kupacId,
                        Radnik = idRadnika.Value
                    };

                    db.Set<TblFaktura>().Add(faktura);
                    await db.SaveChangesAsync();

                    document = CreateInvoiceDocument(faktura, kupac, racuni, stavke, logo);

                    int izmijenjeno = await db.Racuni
                        .Where(x => brojeviRacuna.Contains(x.BrojRacuna) && x.IdFakture == null)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IdFakture, (int?)faktura.IdFakture));

                    if (izmijenjeno != brojeviRacuna.Length)
                        throw new InvalidOperationException("Nisu povezani svi označeni računi.");

                    await transaction.CommitAsync();

                    spremljenaFaktura = faktura.IdFakture;
                }

                _checkedReceiptIds.Clear();

                DatabaseBackupService.StartBackup(Globals.CurrentDbPath);

                if (ReferenceEquals(SelectedBuyer, kupac))
                    await LoadReceiptsAsync(kupac);

                PrintInvoiceDocument(document, spremljenaFaktura);
            }
            catch (Exception ex)
            {
                if (spremljenaFaktura > 0)
                    ShowError($"Faktura broj {spremljenaFaktura} je spremljena.", ex);
                else
                    ShowError("Faktura nije spremljena.", ex);
            }
            finally
            {
                _fakturisanjeUToku = false;
            }
        }

        // ============================================================
        // PONOVNI ISPIS POSTOJEĆE FAKTURE
        // ============================================================

        public async Task PrintFakturaAsync(int idFakture, ImageSource? logo = null)
        {
            if (_fakturisanjeUToku)
                return;

            var kupac = SelectedBuyer;

            if (kupac == null || Firma == null)
                return;

            _fakturisanjeUToku = true;

            try
            {
                FlowDocument document;

                await using (var db = new AppDbContext())
                {
                    string kupacId = GetBuyerFiscalId(kupac);

                    var faktura = await db.Set<TblFaktura>().AsNoTracking()
                        .FirstOrDefaultAsync(x => x.IdFakture == idFakture && x.Kupac == kupacId);

                    if (faktura == null)
                    {
                        ShowMessage("FAKTURA", "Faktura nije pronađena.");
                        return;
                    }

                    var racuni = await GetBuyerReceipts(db, kupac)
                        .Where(x => x.IdFakture == idFakture)
                        .OrderBy(x => x.BrojRacuna)
                        .ToListAsync();

                    if (racuni.Count == 0)
                    {
                        ShowMessage("FAKTURA", "Faktura ne sadrži račune.");
                        return;
                    }

                    var stavke = await LoadInvoiceItemsAsync(db, racuni);

                    document = CreateInvoiceDocument(faktura, kupac, racuni, stavke, logo);
                }

                PrintInvoiceDocument(document, idFakture);
            }
            catch (Exception ex)
            {
                ShowError("Greška pri učitavanju fakture.", ex);
            }
            finally
            {
                _fakturisanjeUToku = false;
            }
        }

        private static async Task<List<TblRacunStavka>> LoadInvoiceItemsAsync(
            AppDbContext db, IReadOnlyCollection<TblRacuni> racuni)
        {
            int[] brojeviRacuna = racuni.Select(x => x.BrojRacuna).ToArray();

            var stavke = await db.RacunStavka.AsNoTracking()
                .Where(x => x.BrojRacuna.HasValue && brojeviRacuna.Contains(x.BrojRacuna.Value))
                .OrderBy(x => x.BrojRacuna)
                .ThenBy(x => x.IdStavke)
                .ToListAsync();

            if (racuni.Any(r => !stavke.Any(s => s.BrojRacuna == r.BrojRacuna)))
                throw new InvalidOperationException("Jedan od računa ne sadrži stavke.");

            var stope = await db.PoreskeStope.AsNoTracking()
                .ToDictionaryAsync(x => x.IdStope, x => x.Postotak);

            foreach (var stavka in stavke)
            {
                if (!stavka.PoreskaStopa.HasValue ||
                    !stope.TryGetValue(stavka.PoreskaStopa.Value, out var postotak) ||
                    !postotak.HasValue || postotak.Value < 0m)
                {
                    throw new InvalidOperationException(
                        $"Nije pronađena ispravna poreska stopa za artikl '{stavka.ArtiklNormativ}'.");
                }

                stavka.PoreskaStopaPostotak = postotak.Value;
            }

            return stavke;
        }

        // ============================================================
        // KREIRANJE DOKUMENTA FAKTURE
        // ============================================================

        private FlowDocument CreateInvoiceDocument(
    TblFaktura faktura,
    TblKupci kupac,
    IReadOnlyList<TblRacuni> racuni,
    IReadOnlyList<TblRacunStavka> stavke,
    ImageSource? logo)
        {
            var firma = Firma ?? throw new InvalidOperationException("Podaci firme nisu učitani.");

            string country = Settings.Default.Country ?? string.Empty;
            bool pdvKorisnik = string.Equals(Settings.Default.PDVKorisnik, "DA", StringComparison.OrdinalIgnoreCase);

            string taxIdLabel = country switch
            {
                "Hrvatska" => "OIB",
                "Srbija" => "PIB",
                _ => "JIB"
            };

            decimal ukupno = stavke.Sum(x => x.Iznos ?? 0m);
            decimal pdvUkupno = 0m;
            decimal pnpUkupno = 0m;

            var pdvPoStopama = new SortedDictionary<decimal, decimal>();
            var pnpPoStopama = new SortedDictionary<decimal, decimal>();

            var obracunStavki = new Dictionary<int, (decimal NetoCijena, decimal Osnovica, decimal PDV, decimal PNP)>();

            // ============================================================
            // OBRAČUN POREZA PO RAČUNIMA I STAVKAMA
            // ============================================================

            foreach (var racun in racuni)
            {
                var stavkeRacuna = stavke.Where(x => x.BrojRacuna == racun.BrojRacuna).ToList();

                decimal pnpStopa = 0m;

                if (country == "Hrvatska" && stavkeRacuna.Any(x => x.PorezNaPotrosnju))
                {
                    if (!racun.PorezNaPotrosnjuStopa.HasValue || racun.PorezNaPotrosnjuStopa.Value < 0m)
                        throw new InvalidOperationException($"Na računu {racun.BrojRacuna} nedostaje stopa poreza na potrošnju.");

                    pnpStopa = racun.PorezNaPotrosnjuStopa.Value;
                }

                decimal pnpRacunaTacno = 0m;
                decimal pnpRacunaZaokruzeno = 0m;

                var grupe = stavkeRacuna
                    .GroupBy(x => pdvKorisnik ? x.PoreskaStopaPostotak!.Value : 0m)
                    .OrderBy(x => x.Key);

                foreach (var grupa in grupe)
                {
                    decimal pdvGrupeTacno = 0m;
                    decimal pdvGrupeZaokruzeno = 0m;

                    foreach (var stavka in grupa.OrderBy(x => x.IdStavke))
                    {
                        decimal bruto = stavka.Iznos ?? 0m;
                        decimal pnp = stavka.PorezNaPotrosnju ? pnpStopa : 0m;
                        decimal djelilac = 100m + grupa.Key + pnp;

                        decimal netoCijena = (stavka.Cijena ?? 0m) * 100m / djelilac;
                        decimal osnovicaTacno = bruto * 100m / djelilac;

                        pdvGrupeTacno += osnovicaTacno * grupa.Key / 100m;
                        pnpRacunaTacno += osnovicaTacno * pnp / 100m;

                        decimal noviPdv = Math.Round(pdvGrupeTacno, 2, MidpointRounding.AwayFromZero);
                        decimal noviPnp = Math.Round(pnpRacunaTacno, 2, MidpointRounding.AwayFromZero);

                        decimal pdvStavke = noviPdv - pdvGrupeZaokruzeno;
                        decimal pnpStavke = noviPnp - pnpRacunaZaokruzeno;

                        pdvGrupeZaokruzeno = noviPdv;
                        pnpRacunaZaokruzeno = noviPnp;

                        decimal osnovicaStavke = bruto - pdvStavke - pnpStavke;

                        obracunStavki.Add(stavka.IdStavke, (netoCijena, osnovicaStavke, pdvStavke, pnpStavke));
                    }

                    if (pdvKorisnik)
                    {
                        pdvPoStopama[grupa.Key] = pdvPoStopama.GetValueOrDefault(grupa.Key) + pdvGrupeZaokruzeno;
                        pdvUkupno += pdvGrupeZaokruzeno;
                    }
                }

                if (pnpStopa > 0m)
                    pnpPoStopama[pnpStopa] = pnpPoStopama.GetValueOrDefault(pnpStopa) + pnpRacunaZaokruzeno;

                pnpUkupno += pnpRacunaZaokruzeno;
            }

            decimal osnovicaUkupno = ukupno - pdvUkupno - pnpUkupno;

            bool prikaziPnpKolonu = pdvKorisnik && pnpPoStopama.Count > 0;

            // ============================================================
            // DOKUMENT
            // ============================================================

            var doc = new FlowDocument
            {
                PageWidth = 793.7,
                PageHeight = 1122.5,
                PagePadding = new Thickness(48),
                ColumnWidth = double.PositiveInfinity,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12,
                Foreground = Brushes.Black
            };

            // ============================================================
            // ZAGLAVLJE
            // ============================================================

            var header = new Table { CellSpacing = 0 };

            header.Columns.Add(new TableColumn { Width = new GridLength(340) });
            header.Columns.Add(new TableColumn { Width = new GridLength(340) });

            var headerGroup = new TableRowGroup();
            header.RowGroups.Add(headerGroup);

            var titleRow = new TableRow();
            headerGroup.Rows.Add(titleRow);

            var logoPar = new Paragraph();

            if (logo != null)
            {
                var image = new Image
                {
                    Source = logo,
                    Width = 100,
                    Height = 65,
                    Stretch = Stretch.Uniform
                };

                logoPar.Inlines.Add(new InlineUIContainer(image));
            }

            titleRow.Cells.Add(new TableCell(logoPar));

            titleRow.Cells.Add(new TableCell(new Paragraph(new Run($"FAKTURA {faktura.IdFakture}"))
            {
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Right
            }));

            // ============================================================
            // PODACI PRODAVCA I KUPCA
            // ============================================================

            var dataRow = new TableRow();
            headerGroup.Rows.Add(dataRow);

            var firmaPar = new Paragraph { FontSize = 12 };

            firmaPar.Inlines.Add(new Run(firma.NazivFirme ?? string.Empty)
            {
                FontWeight = FontWeights.Bold
            });

            firmaPar.Inlines.Add($"\n{firma.Adresa}\n{firma.Grad}");
            firmaPar.Inlines.Add($"\n{taxIdLabel}: {firma.JIB}");

            if (pdvKorisnik && country != "Srbija" && !string.IsNullOrWhiteSpace(firma.PDV))
                firmaPar.Inlines.Add($"\n{(country == "Hrvatska" ? "PDV ID" : "PDV broj")}: {firma.PDV}");

            if (!string.IsNullOrWhiteSpace(firma.ZiroRacun))
                firmaPar.Inlines.Add($"\nŽiroračun: {firma.ZiroRacun}");

            if (!string.IsNullOrWhiteSpace(firma.Email))
                firmaPar.Inlines.Add($"\n{firma.Email}");

            dataRow.Cells.Add(new TableCell(firmaPar));

            var kupacPar = new Paragraph { FontSize = 12 };

            kupacPar.Inlines.Add(new Run("KUPAC\n") { FontWeight = FontWeights.Bold });
            kupacPar.Inlines.Add(new Run(kupac.Kupac ?? string.Empty) { FontWeight = FontWeights.Bold });
            kupacPar.Inlines.Add($"\n{kupac.Adresa}\n{kupac.Mjesto}");
            kupacPar.Inlines.Add($"\n{taxIdLabel}: {kupac.JIB}");

            if (country == "Srbija" && !string.IsNullOrWhiteSpace(kupac.JBKJS))
                kupacPar.Inlines.Add($"\nJBKJS: {kupac.JBKJS}");

            if (country != "Srbija" && !string.IsNullOrWhiteSpace(kupac.PDV))
                kupacPar.Inlines.Add($"\n{(country == "Hrvatska" ? "PDV ID" : "PDV broj")}: {kupac.PDV}");

            dataRow.Cells.Add(new TableCell(kupacPar));

            doc.Blocks.Add(header);

            // ============================================================
            // PODACI FAKTURE I FISKALNIH RAČUNA
            // ============================================================

            var infoTable = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 15, 0, 10)
            };

            infoTable.Columns.Add(new TableColumn { Width = new GridLength(340) });
            infoTable.Columns.Add(new TableColumn { Width = new GridLength(340) });

            var infoGroup = new TableRowGroup();
            infoTable.RowGroups.Add(infoGroup);

            var infoRow = new TableRow();
            infoGroup.Rows.Add(infoRow);

            var info = new Paragraph { FontSize = 12, Margin = new Thickness(0) };

            info.Inlines.Add($"Datum izdavanja: {faktura.Datum:dd.MM.yyyy}\n");
            info.Inlines.Add($"Mjesto izdavanja: {firma.Grad}\n");
            info.Inlines.Add($"Način plaćanja: {racuni[0].NacinPlacanjaName}");

            if (country == "Srbija")
                info.Inlines.Add($"\nDatum prometa: {racuni.Max(x => x.Datum):dd.MM.yyyy}");

            infoRow.Cells.Add(new TableCell(info));

            var fiskalniRacuni = new Paragraph { FontSize = 12, Margin = new Thickness(0) };

            fiskalniRacuni.Inlines.Add(new Run("Broj fiskalnog računa / Datum prometa:"));

            foreach (var racun in racuni.OrderBy(x => x.Datum).ThenBy(x => x.BrojRacuna))
                fiskalniRacuni.Inlines.Add($"\n{racun.BrojFiskalnogRacuna} / {racun.Datum:dd.MM.yyyy}");

            infoRow.Cells.Add(new TableCell(fiskalniRacuni));

            doc.Blocks.Add(infoTable);

            // ============================================================
            // STAVKE FAKTURE
            // ============================================================

            var table = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 12, 0, 12)
            };

            double[] widths;
            string[] columns;

            if (prikaziPnpKolonu)
            {
                widths = new double[] { 28, 166, 32, 52, 76, 80, 48, 66, 62, 70 };
                columns = new[] { "R.br.", "Artikl", "JM", "Kol.", "Neto cijena", "Osnovica", "PDV %", "PDV", "PNP", "Iznos" };
            }
            else if (pdvKorisnik)
            {
                widths = new double[] { 28, 180, 35, 55, 85, 85, 50, 75, 87 };
                columns = new[] { "R.br.", "Artikl", "JM", "Kol.", "Neto cijena", "Osnovica", "PDV %", "PDV", "Iznos" };
            }
            else
            {
                widths = new double[] { 30, 315, 45, 75, 105, 110 };
                columns = new[] { "R.br.", "Artikl", "JM", "Količina", "Cijena", "Iznos" };
            }

            foreach (double width in widths)
                table.Columns.Add(new TableColumn { Width = new GridLength(width) });

            var columnsGroup = new TableRowGroup();
            table.RowGroups.Add(columnsGroup);

            var columnsRow = new TableRow();
            columnsGroup.Rows.Add(columnsRow);

            foreach (string column in columns)
            {
                columnsRow.Cells.Add(new TableCell(new Paragraph(new Run(column)))
                {
                    FontWeight = FontWeights.SemiBold,
                    TextAlignment = TextAlignment.Center,
                    Padding = new Thickness(3),
                    FontSize = 11,
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(0, 0, 0, 1)
                });
            }

            var bodyGroup = new TableRowGroup();
            table.RowGroups.Add(bodyGroup);

            int redniBroj = 1;

            foreach (var stavka in stavke)
            {
                var obracun = obracunStavki[stavka.IdStavke];

                var row = new TableRow { FontSize = 11 };

                bodyGroup.Rows.Add(row);

                row.Cells.Add(CreateCell(redniBroj++.ToString(), TextAlignment.Center));
                row.Cells.Add(CreateCell(stavka.ArtiklNormativ ?? stavka.Artikl, TextAlignment.Left));
                row.Cells.Add(CreateCell(stavka.JedinicaMjereName, TextAlignment.Center));
                row.Cells.Add(CreateCell(stavka.Kolicina?.ToString("0.###"), TextAlignment.Right));

                if (pdvKorisnik)
                {
                    row.Cells.Add(CreateCell(obracun.NetoCijena.ToString("0.00####"), TextAlignment.Right));
                    row.Cells.Add(CreateCell(obracun.Osnovica.ToString("N2"), TextAlignment.Right));
                    row.Cells.Add(CreateCell(stavka.PoreskaStopaPostotak?.ToString("0.##"), TextAlignment.Right));
                    row.Cells.Add(CreateCell(obracun.PDV.ToString("N2"), TextAlignment.Right));

                    if (prikaziPnpKolonu)
                        row.Cells.Add(CreateCell(obracun.PNP.ToString("N2"), TextAlignment.Right));
                }
                else
                {
                    row.Cells.Add(CreateCell(stavka.Cijena?.ToString("N2"), TextAlignment.Right));
                }

                row.Cells.Add(CreateCell(stavka.Iznos?.ToString("N2"), TextAlignment.Right));

                foreach (TableCell cell in row.Cells)
                    cell.FontSize = 11;
            }

            doc.Blocks.Add(table);

            // ============================================================
            // UKUPNI IZNOSI
            // ============================================================

            var totalTable = new Table { CellSpacing = 0 };

            totalTable.Columns.Add(new TableColumn { Width = new GridLength(310) });
            totalTable.Columns.Add(new TableColumn { Width = new GridLength(230) });
            totalTable.Columns.Add(new TableColumn { Width = new GridLength(140) });

            var totalGroup = new TableRowGroup();
            totalTable.RowGroups.Add(totalGroup);

            if (pdvKorisnik || pnpPoStopama.Count > 0)
                AddTotalRow(totalGroup, "Osnovica", osnovicaUkupno);

            if (pdvKorisnik)
            {
                foreach (var pdv in pdvPoStopama)
                    AddTotalRow(totalGroup, $"PDV {pdv.Key:0.##}%", pdv.Value);
            }

            foreach (var pnp in pnpPoStopama)
                AddTotalRow(totalGroup, $"Porez na potrošnju {pnp.Key:0.##}%", pnp.Value);

            AddTotalRow(totalGroup, "UKUPNO", ukupno, true);

            doc.Blocks.Add(totalTable);

            // ============================================================
            // NAPOMENE
            // ============================================================

            if (!pdvKorisnik)
            {
                string napomena = country switch
                {
                    "Hrvatska" => "Oslobođeno plaćanja PDV-a prema članku 90. stavku 1. Zakona o PDV-u.",
                    "Srbija" => "PDV nije obračunat u skladu sa članom 33. Zakona o PDV-u.",
                    "RepublikaSrpska" => "Izdavalac fakture nije registrovan kao obveznik PDV-a.",
                    "FederacijaBiH" => "Izdavalac fakture nije registrovan kao obveznik PDV-a.",
                    _ => "Izdavalac fakture nije u sistemu PDV-a."
                };

                doc.Blocks.Add(new Paragraph(new Run(napomena))
                {
                    FontSize = 12,
                    Margin = new Thickness(0, 15, 0, 0)
                });
            }

            if (racuni[0].NacinPlacanja == 3)
            {
                doc.Blocks.Add(new Paragraph(new Run("Rok plaćanja: 15 dana od prijema fakture."))
                {
                    FontSize = 12,
                    Margin = new Thickness(0, 15, 0, 0)
                });
            }

            // ============================================================
            // POTPISI
            // ============================================================

            var potpisTable = new Table
            {
                Margin = new Thickness(0, 35, 0, 0)
            };

            potpisTable.Columns.Add(new TableColumn { Width = new GridLength(340) });
            potpisTable.Columns.Add(new TableColumn { Width = new GridLength(340) });

            var potpisGroup = new TableRowGroup();
            potpisTable.RowGroups.Add(potpisGroup);

            var potpisRow = new TableRow();
            potpisGroup.Rows.Add(potpisRow);

            potpisRow.Cells.Add(new TableCell(new Paragraph(new Run("__________________________\nPotpis prodavca"))
            {
                TextAlignment = TextAlignment.Center,
                FontSize = 12
            }));

            potpisRow.Cells.Add(new TableCell(new Paragraph(new Run("__________________________\nPotpis kupca"))
            {
                TextAlignment = TextAlignment.Center,
                FontSize = 12
            }));

            doc.Blocks.Add(potpisTable);

            return doc;
        }

        // ============================================================
        // POMOĆNE METODE FAKTURE
        // ============================================================

        private static TableCell CreateCell(string? text, TextAlignment alignment)
        {
            return new TableCell(new Paragraph(new Run(text ?? string.Empty)))
            {
                TextAlignment = alignment,
                Padding = new Thickness(3),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(0, 0, 0, 0.5),
                FontSize = 10
            };
        }

        private static TableCell CreateTotalCell(string text, TextAlignment alignment, bool isBold = false)
        {
            var paragraph = new Paragraph(new Run(text));

            if (isBold)
                paragraph.FontWeight = FontWeights.Bold;

            return new TableCell(paragraph)
            {
                TextAlignment = alignment,
                Padding = new Thickness(4),
                BorderThickness = new Thickness(0),
                FontSize = isBold ? 12 : 11
            };
        }

        private static void AddTotalRow(TableRowGroup group, string label, decimal amount, bool bold = false)
        {
            var row = new TableRow();

            row.Cells.Add(CreateTotalCell(string.Empty, TextAlignment.Right));
            row.Cells.Add(CreateTotalCell(label, TextAlignment.Right, bold));
            row.Cells.Add(CreateTotalCell($"{amount:N2} {Globals.Valuta}", TextAlignment.Right, bold));

            group.Rows.Add(row);
        }

        private static void PrintInvoiceDocument(FlowDocument document, int idFakture)
        {
            try
            {
                var printDialog = new PrintDialog
                {
                    PrintQueue = LocalPrintServer.GetDefaultPrintQueue()
                };

                if (printDialog.ShowDialog() != true)
                    return;

                IDocumentPaginatorSource source = document;

                printDialog.PrintDocument(source.DocumentPaginator, $"Faktura br. {idFakture}");
            }
            catch (Exception ex)
            {
                ShowError($"Faktura broj {idFakture} je spremljena, ali štampanje nije uspjelo.", ex);
            }
        }

        // ============================================================
        // PORUKE
        // ============================================================

        private static void ShowMessage(string title, string message)
        {
            var popup = new MyMessageBox
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            popup.MessageTitle.Text = title;
            popup.MessageText.Text = message;
            popup.ShowDialog();
        }

        private static void ShowError(string message, Exception ex)
        {
            Debug.WriteLine(ex);

            ShowMessage("GREŠKA", message + Environment.NewLine + ex.Message);
        }

        protected virtual void OnErrorOccurred(string? message)
        {
            ErrorOccurred?.Invoke(this, message);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}