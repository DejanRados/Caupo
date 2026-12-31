using Caupo.Data;
using Caupo.Models;
using Caupo.Properties;
using Caupo.Views;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Printing;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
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

        public decimal UkupanPromet => Receipts
            .Where(x => !string.Equals(x.Reklamiran, "DA", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(x.TipRacuna, "Storno", StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Iznos ?? 0m);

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

                SelectedReceipt = null;
                Receipts.Clear();
                ReceiptItems.Clear();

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
            return SelectedBuyer != null &&
                   !BuyerPopupViewModel.IsCitizen(SelectedBuyer.Kupac);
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
                ShowMessage("PODACI KUPCA",
                    "Kupac sa istim poreskim identifikacionim brojem već postoji.");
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

                var entity = await db.Kupci.FirstOrDefaultAsync(x =>
                    x.IdKupca == selected.IdKupca);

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

                SelectedBuyer =
                    BuyersFilter?.FirstOrDefault(x => x.IdKupca == selectedId) ??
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

            // Podrška i za ranije račune u Srbiji na kojima je sačuvan samo PIB.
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
                new[]
                {
                    new SqliteParameter("$fiscalId", fiscalId)
                });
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
                        Fakturisan = r.Fakturisan,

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

                if (!ReferenceEquals(SelectedBuyer, kupac))
                    return;

                SelectedReceipt = null;
                Receipts.Clear();

                foreach (var receipt in receipts)
                    Receipts.Add(receipt);

                OnPropertyChanged(nameof(UkupanPromet));

                SelectedReceipt = Receipts.FirstOrDefault();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);

                if (!ReferenceEquals(SelectedBuyer, kupac))
                    return;

                SelectedReceipt = null;
                Receipts.Clear();
                ReceiptItems.Clear();

                OnPropertyChanged(nameof(UkupanPromet));

                ShowError("Greška pri učitavanju računa kupca.", ex);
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
                            ? postotak
                            : null;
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
        // FAKTURA
        // ============================================================

        public void PrintFaktura(
            ObservableCollection<TblRacunStavka> stavkeFakture,
            string nazivFirme, string adresa, string grad, string jib, string pdv, string zr,
            TblKupci kupac, string brojFakture, string brojFiskalnogRacuna,
            DateTime datumIzdavanja, string nacinPlacanja, ImageSource logo = null)
        {
            var racun = SelectedReceipt;

            if (racun == null || stavkeFakture.Count == 0 ||
                stavkeFakture.Any(x => x.BrojRacuna != racun.BrojRacuna))
            {
                ShowMessage("FAKTURA", "Stavke odabranog računa nisu učitane.");
                return;
            }

            var neispravnaStavka = stavkeFakture.FirstOrDefault(x =>
                !x.PoreskaStopaPostotak.HasValue || x.PoreskaStopaPostotak.Value < 0m);

            if (neispravnaStavka != null)
            {
                ShowMessage("GREŠKA",
                    $"Nije pronađena ispravna poreska stopa za artikl " +
                    $"'{neispravnaStavka.ArtiklNormativ}'.\n\n" +
                    "Provjerite poreske stope u podešavanjima.");

                return;
            }

            if (stavkeFakture.Any(x => x.PorezNaPotrosnju) &&
                (!racun.PorezNaPotrosnjuStopa.HasValue || racun.PorezNaPotrosnjuStopa.Value < 0m))
            {
                ShowMessage("GREŠKA", "Na računu nedostaje ispravna stopa poreza na potrošnju.");
                return;
            }

            decimal ukupnoZaPlacanje = stavkeFakture.Sum(x => x.Iznos ?? 0m);

            decimal pdvIznos = stavkeFakture
                .GroupBy(x => x.PoreskaStopaPostotak!.Value)
                .Sum(grupa =>
                {
                    decimal pdvStopa = grupa.Key;

                    decimal pdvGrupe = grupa.Sum(stavka =>
                    {
                        decimal bruto = stavka.Iznos ?? 0m;

                        decimal pnpStopa = stavka.PorezNaPotrosnju
                            ? racun.PorezNaPotrosnjuStopa!.Value
                            : 0m;

                        decimal osnovica = bruto * 100m / (100m + pdvStopa + pnpStopa);

                        return osnovica * pdvStopa / 100m;
                    });

                    return Math.Round(pdvGrupe, 2, MidpointRounding.AwayFromZero);
                });

            decimal ukupanIznos = ukupnoZaPlacanje - pdvIznos;

            FlowDocument doc = new FlowDocument
            {
                PageWidth = 700,
                PageHeight = 1122,
                ColumnWidth = double.PositiveInfinity,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 10,
                PagePadding = new Thickness(50)
            };

            // ========================================================
            // ZAGLAVLJE FAKTURE
            // ========================================================

            Table headerTable = new Table();

            headerTable.Columns.Add(new TableColumn { Width = new GridLength(100) });
            headerTable.Columns.Add(new TableColumn { Width = new GridLength(250) });
            headerTable.Columns.Add(new TableColumn { Width = new GridLength(350) });

            TableRowGroup trg = new TableRowGroup();
            headerTable.RowGroups.Add(trg);

            TableRow titleRow = new TableRow();
            trg.Rows.Add(titleRow);

            Paragraph logoPar = new Paragraph();

            if (logo != null)
            {
                System.Windows.Controls.Image img = new System.Windows.Controls.Image
                {
                    Source = logo,
                    Width = 80,
                    Height = 60,
                    Stretch = Stretch.Uniform
                };

                InlineUIContainer logoContainer = new InlineUIContainer(img);
                logoPar.Inlines.Add(logoContainer);
            }
            else
            {
                logoPar.Inlines.Add(new Run("LOGO"));
            }

            titleRow.Cells.Add(new TableCell(logoPar)
            {
                BorderThickness = new Thickness(0),
                TextAlignment = TextAlignment.Left
            });

            Paragraph naslovFakture = new Paragraph
            {
                TextAlignment = TextAlignment.Center,
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 0)
            };

            naslovFakture.Inlines.Add("FAKTURA");

            titleRow.Cells.Add(new TableCell(naslovFakture)
            {
                BorderThickness = new Thickness(1)
            });

            Paragraph brojFakturePar = new Paragraph
            {
                TextAlignment = TextAlignment.Left,
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 0)
            };

            brojFakturePar.Inlines.Add($"Br: {brojFakture}");

            titleRow.Cells.Add(new TableCell(brojFakturePar)
            {
                BorderThickness = new Thickness(0)
            });

            TableRow dataRow = new TableRow();
            trg.Rows.Add(dataRow);

            Paragraph firmaPar = new Paragraph
            {
                TextAlignment = TextAlignment.Left,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, 10, 0, 0)
            };

            firmaPar.Inlines.Add(new Run(nazivFirme) { FontWeight = FontWeights.Bold });
            firmaPar.Inlines.Add(Environment.NewLine);
            firmaPar.Inlines.Add(adresa + Environment.NewLine);
            firmaPar.Inlines.Add(grad + Environment.NewLine);
            firmaPar.Inlines.Add("JIB: " + jib + Environment.NewLine);
            firmaPar.Inlines.Add("PDV: " + pdv + Environment.NewLine);
            firmaPar.Inlines.Add("Žiro račun: " + zr);

            dataRow.Cells.Add(new TableCell(firmaPar)
            {
                BorderThickness = new Thickness(0)
            });

            dataRow.Cells.Add(new TableCell(new Paragraph())
            {
                BorderThickness = new Thickness(0)
            });

            Paragraph kupacPar = new Paragraph
            {
                TextAlignment = TextAlignment.Left,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, 10, 0, 0)
            };

            kupacPar.Inlines.Add("KUPAC:\n");
            kupacPar.Inlines.Add(new Run(kupac.Kupac) { FontWeight = FontWeights.Bold });
            kupacPar.Inlines.Add(Environment.NewLine);
            kupacPar.Inlines.Add(kupac.Adresa + Environment.NewLine);
            kupacPar.Inlines.Add(kupac.Mjesto + Environment.NewLine);
            kupacPar.Inlines.Add("JIB: " + kupac.JIB);

            dataRow.Cells.Add(new TableCell(kupacPar)
            {
                BorderThickness = new Thickness(0)
            });

            doc.Blocks.Add(headerTable);
            doc.Blocks.Add(new Paragraph(new Run(" ")) { FontSize = 10 });

            // ========================================================
            // INFORMACIJE O FAKTURI
            // ========================================================

            Table infoTable = new Table();

            infoTable.Columns.Add(new TableColumn { Width = new GridLength(150) });
            infoTable.Columns.Add(new TableColumn { Width = new GridLength(200) });
            infoTable.Columns.Add(new TableColumn { Width = new GridLength(150) });
            infoTable.Columns.Add(new TableColumn { Width = new GridLength(200) });

            TableRowGroup infoGroup = new TableRowGroup();
            infoTable.RowGroups.Add(infoGroup);

            TableRow infoRow1 = new TableRow();
            infoGroup.Rows.Add(infoRow1);

            infoRow1.Cells.Add(CreateInfoCell("Mjesto izdavanja:", TextAlignment.Left, true));
            infoRow1.Cells.Add(CreateInfoCell(Regex.Replace(grad, @"\d", ""), TextAlignment.Left, false));
            infoRow1.Cells.Add(CreateInfoCell("Način plaćanja:", TextAlignment.Left, true));
            infoRow1.Cells.Add(CreateInfoCell(nacinPlacanja.ToString(), TextAlignment.Left, false));

            TableRow infoRow2 = new TableRow();
            infoGroup.Rows.Add(infoRow2);

            infoRow2.Cells.Add(CreateInfoCell("Datum izdavanja:", TextAlignment.Left, true));
            infoRow2.Cells.Add(CreateInfoCell(datumIzdavanja.ToString("dd.MM.yyyy"), TextAlignment.Left, false));
            infoRow2.Cells.Add(CreateInfoCell("Broj fiskalnog računa", TextAlignment.Left, true));
            infoRow2.Cells.Add(CreateInfoCell(brojFiskalnogRacuna, TextAlignment.Left, false));

            doc.Blocks.Add(infoTable);
            doc.Blocks.Add(new Paragraph(new Run(" ")) { FontSize = 10 });

            // ========================================================
            // TABELA STAVKI
            // ========================================================

            Table table = new Table
            {
                CellSpacing = 0
            };

            doc.Blocks.Add(table);

            table.Columns.Add(new TableColumn { Width = new GridLength(30) });
            table.Columns.Add(new TableColumn { Width = new GridLength(200) });
            table.Columns.Add(new TableColumn { Width = new GridLength(50) });
            table.Columns.Add(new TableColumn { Width = new GridLength(80) });
            table.Columns.Add(new TableColumn { Width = new GridLength(80) });
            table.Columns.Add(new TableColumn { Width = new GridLength(80) });
            table.Columns.Add(new TableColumn { Width = new GridLength(80) });

            TableRowGroup headerGroup = new TableRowGroup();
            table.RowGroups.Add(headerGroup);

            TableRow headerRow = new TableRow();
            headerGroup.Rows.Add(headerRow);

            string[] kolone = { "", "Artikl", "JM", "Količina", "Cijena", "PDV %", "Iznos" };

            foreach (var col in kolone)
            {
                TableCell cell = new TableCell(new Paragraph(new Run(col)))
                {
                    FontWeight = FontWeights.Medium,
                    TextAlignment = TextAlignment.Center,
                    Padding = new Thickness(4),
                    FontSize = 9,
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(0, 0, 0, 1.5)
                };

                headerRow.Cells.Add(cell);
            }

            TableRowGroup bodyGroup = new TableRowGroup();
            table.RowGroups.Add(bodyGroup);

            int rednibroj = 1;

            foreach (var stavka in stavkeFakture)
            {
                TableRow row = new TableRow();
                bodyGroup.Rows.Add(row);

                row.Cells.Add(CreateCell(rednibroj.ToString(), TextAlignment.Center));
                row.Cells.Add(CreateCell(stavka.ArtiklNormativ, TextAlignment.Left));
                row.Cells.Add(CreateCell(stavka.JedinicaMjereName, TextAlignment.Center));
                row.Cells.Add(CreateCell(stavka.Kolicina?.ToString("F2"), TextAlignment.Right));
                row.Cells.Add(CreateCell(stavka.Cijena?.ToString("F2"), TextAlignment.Right));
                row.Cells.Add(CreateCell(stavka.PoreskaStopaPostotak!.Value.ToString("F2"), TextAlignment.Right));
                row.Cells.Add(CreateCell(stavka.Iznos?.ToString("F2"), TextAlignment.Right));

                rednibroj++;
            }

            doc.Blocks.Add(new Paragraph(new Run(" ")) { FontSize = 10 });

            // ========================================================
            // UKUPNI IZNOSI
            // ========================================================

            Table totalTable = new Table();

            totalTable.Columns.Add(new TableColumn { Width = new GridLength(300) });
            totalTable.Columns.Add(new TableColumn { Width = new GridLength(150) });
            totalTable.Columns.Add(new TableColumn { Width = new GridLength(150) });

            TableRowGroup totalGroup = new TableRowGroup();
            totalTable.RowGroups.Add(totalGroup);

            TableRow totalRow1 = new TableRow();
            totalGroup.Rows.Add(totalRow1);

            totalRow1.Cells.Add(CreateTotalCell("", TextAlignment.Right));
            totalRow1.Cells.Add(CreateTotalCell("Iznos bez PDV:", TextAlignment.Center, true));
            totalRow1.Cells.Add(CreateTotalCell($"{ukupanIznos:F2} {Globals.Valuta} ", TextAlignment.Right));

            TableRow totalRow2 = new TableRow();
            totalGroup.Rows.Add(totalRow2);

            totalRow2.Cells.Add(CreateTotalCell("", TextAlignment.Right));
            totalRow2.Cells.Add(CreateTotalCell("Ukupno PDV :", TextAlignment.Center, true));
            totalRow2.Cells.Add(CreateTotalCell($"{pdvIznos:F2} {Globals.Valuta} ", TextAlignment.Right));

            TableRow totalRow3 = new TableRow();
            totalGroup.Rows.Add(totalRow3);

            totalRow3.Cells.Add(CreateTotalCell("", TextAlignment.Right));
            totalRow3.Cells.Add(CreateTotalCell("UKUPNO ZA PLAĆANJE:", TextAlignment.Center, true));
            totalRow3.Cells.Add(CreateTotalCell($"{ukupnoZaPlacanje:F2} {Globals.Valuta} ", TextAlignment.Right, true));

            doc.Blocks.Add(totalTable);

            // ========================================================
            // FOOTER I POTPISI
            // ========================================================

            doc.Blocks.Add(new Paragraph(new Run(" ")) { FontSize = 15 });

            Paragraph napomena = new Paragraph
            {
                TextAlignment = TextAlignment.Left,
                FontSize = 10,
                FontStyle = FontStyles.Italic
            };

            napomena.Inlines.Add("Napomena: Faktura je generisana elektronski i vrijedi bez pečata i potpisa.");

            doc.Blocks.Add(napomena);
            doc.Blocks.Add(new Paragraph(new Run(" ")) { FontSize = 20 });

            Table potpisTable = new Table();

            potpisTable.Columns.Add(new TableColumn { Width = new GridLength(350) });
            potpisTable.Columns.Add(new TableColumn { Width = new GridLength(350) });

            TableRowGroup potpisGroup = new TableRowGroup();
            potpisTable.RowGroups.Add(potpisGroup);

            TableRow potpisRow = new TableRow();
            potpisGroup.Rows.Add(potpisRow);

            Paragraph potpisProdavac = new Paragraph
            {
                TextAlignment = TextAlignment.Center,
                FontSize = 11
            };

            potpisProdavac.Inlines.Add("__________________________\n");
            potpisProdavac.Inlines.Add("Potpis prodavca");

            Paragraph potpisKupac = new Paragraph
            {
                TextAlignment = TextAlignment.Center,
                FontSize = 11
            };

            potpisKupac.Inlines.Add("__________________________\n");
            potpisKupac.Inlines.Add("Potpis kupca");

            potpisRow.Cells.Add(new TableCell(potpisProdavac) { BorderThickness = new Thickness(0) });
            potpisRow.Cells.Add(new TableCell(potpisKupac) { BorderThickness = new Thickness(0) });

            doc.Blocks.Add(potpisTable);

            // ========================================================
            // ŠTAMPA
            // ========================================================

            try
            {
                PrintDialog printDlg = new PrintDialog();

                printDlg.PrintQueue = LocalPrintServer.GetDefaultPrintQueue();

                if (printDlg.ShowDialog() == true)
                {
                    IDocumentPaginatorSource idpSource = doc;

                    printDlg.PrintDocument(idpSource.DocumentPaginator,
                        "Faktura br. " + brojFakture);
                }
            }
            catch (Exception ex)
            {
                ShowError("Greška pri štampanju.", ex);
            }
        }

        // ============================================================
        // POMOĆNE METODE FAKTURE
        // ============================================================

        private TableCell CreateCell(string text, TextAlignment alignment)
        {
            return new TableCell(new Paragraph(new Run(text)))
            {
                TextAlignment = alignment,
                Padding = new Thickness(3),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(0, 0, 0, 0.5),
                FontSize = 9
            };
        }

        private TableCell CreateInfoCell(string text, TextAlignment alignment, bool isBold)
        {
            Paragraph paragraph = new Paragraph(new Run(text));

            if (isBold)
                paragraph.FontWeight = FontWeights.Medium;

            return new TableCell(paragraph)
            {
                TextAlignment = alignment,
                Padding = new Thickness(2),
                BorderThickness = new Thickness(0),
                FontSize = 10
            };
        }

        private TableCell CreateTotalCell(string text, TextAlignment alignment, bool isBold = false)
        {
            Paragraph paragraph = new Paragraph(new Run(text));

            if (isBold)
                paragraph.FontWeight = FontWeights.Bold;

            return new TableCell(paragraph)
            {
                TextAlignment = alignment,
                Padding = new Thickness(4),
                BorderThickness = new Thickness(0),
                FontSize = 10
            };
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