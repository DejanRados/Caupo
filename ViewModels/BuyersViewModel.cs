using Caupo.Data;
using Caupo.Models;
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
        public ObservableCollection<DatabaseTables.TblKupci> Buyers { get; set; } = new();
        public ObservableCollection<DatabaseTables.TblRacuni> Receipts { get; set; } = new();
        public ObservableCollection<DatabaseTables.TblRacunStavka> ReceiptItems { get; set; } = new();

        private DatabaseTables.TblRacuni? _selectedReceipt;

        public DatabaseTables.TblRacuni? SelectedReceipt
        {
            get => _selectedReceipt;
            set
            {
                if (_selectedReceipt != value)
                {
                    _selectedReceipt = value;
                    OnPropertyChanged(nameof(SelectedReceipt));

                    ReceiptItems.Clear();

                    if (value != null)
                        _ = LoadReceiptItemsAsync(value);
                }
            }
        }

        private DatabaseTables.TblKupci? _selectedBuyer;

        public DatabaseTables.TblKupci? SelectedBuyer
        {
            get => _selectedBuyer;
            set
            {
                if (_selectedBuyer != value)
                {
                    _selectedBuyer = value;
                    OnPropertyChanged(nameof(SelectedBuyer));

                    Receipts.Clear();
                    SelectedReceipt = null;

                    if (value != null)
                        _ = LoadReceiptsAsync(value);

                    EditBuyerCommand.NotifyCanExecuteChanged();
                    DeleteBuyerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private DatabaseTables.TblFirma? _firma;

        public DatabaseTables.TblFirma? Firma
        {
            get => _firma;
            set
            {
                _firma = value;
                OnPropertyChanged(nameof(Firma));
            }
        }

        private ObservableCollection<TblKupci>? buyersFilter;

        public ObservableCollection<TblKupci>? BuyersFilter
        {
            get => buyersFilter;
            set
            {
                buyersFilter = value;
                OnPropertyChanged(nameof(BuyersFilter));
                OnPropertyChanged(nameof(SearchSuggestions));
            }
        }

        public IEnumerable<SearchSuggestion> SearchSuggestions =>
            (BuyersFilter ?? Enumerable.Empty<TblKupci>())
            .Select(buyer => new SearchSuggestion
            {
                Title = buyer.Kupac ?? string.Empty,
                Subtitle = buyer.Mjesto ?? string.Empty,
                Detail = buyer.JIB?.ToString() ?? string.Empty,
                Item = buyer
            });

        public string? _searchText;

        public string? SearchText
        {
            get => _searchText;
            set
            {
                if (_searchText != value)
                {
                    _searchText = value;
                    OnPropertyChanged(nameof(SearchText));
                    Debug.WriteLine("SearchText changed to: " + value);
                    FilterItems(_searchText);
                }
            }
        }

        public event Func<TblKupci?, TblKupci?>? OpenBuyerPopupRequested;
        public event Func<string, bool?>? ConfirmDeleteRequested;

        // ============================================================
        // NAVIGACIJA
        // ============================================================

        public IRelayCommand FirstBuyerCommand { get; }
        public IRelayCommand PreviousBuyerCommand { get; }
        public IRelayCommand NextBuyerCommand { get; }
        public IRelayCommand LastBuyerCommand { get; }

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

            int index = BuyersFilter.IndexOf(SelectedBuyer);

            if (index < 0)
            {
                SelectedBuyer = direction > 0
                    ? BuyersFilter[0]
                    : BuyersFilter[BuyersFilter.Count - 1];

                return;
            }

            int next = index + direction;

            if (next >= 0 && next < BuyersFilter.Count)
                SelectedBuyer = BuyersFilter[next];
        }

        public BuyersViewModel()
        {
            FirstBuyerCommand = new RelayCommand(() => NavigateToBuyer(0));
            PreviousBuyerCommand = new RelayCommand(() => NavigateBuyer(-1));
            NextBuyerCommand = new RelayCommand(() => NavigateBuyer(1));
            LastBuyerCommand = new RelayCommand(() => NavigateToBuyer(-1));

            Buyers = new ObservableCollection<TblKupci>();
            BuyersFilter = new ObservableCollection<TblKupci>();
            Receipts = new ObservableCollection<TblRacuni>();
            ReceiptItems = new ObservableCollection<DatabaseTables.TblRacunStavka>();

            Debug.WriteLine("SearchText = " + SearchText);
        }

        // ============================================================
        // UREĐIVANJE KUPCA
        // ============================================================

        [RelayCommand(CanExecute = nameof(CanEditDelete))]
        private async Task EditBuyerAsync()
        {
            if (SelectedBuyer == null || SelectedBuyer.Kupac == "Gradjani")
                return;

            var updated = OpenBuyerPopupRequested?.Invoke(SelectedBuyer);

            if (updated != null)
            {
                using var db = new AppDbContext();

                db.Kupci.Update(updated);
                await db.SaveChangesAsync();

                var index = Buyers.IndexOf(SelectedBuyer);

                if (index >= 0)
                    Buyers[index] = updated;

                FilterItems(SearchText);
                SelectedBuyer = updated;
            }
        }

        [RelayCommand]
        private async Task AddBuyerAsync()
        {
            var newBuyer = OpenBuyerPopupRequested?.Invoke(null);

            if (newBuyer != null)
            {
                using var db = new AppDbContext();

                db.Kupci.Add(newBuyer);
                await db.SaveChangesAsync();

                Buyers.Add(newBuyer);
                FilterItems(SearchText);
                SelectedBuyer = newBuyer;
            }
        }

        private bool CanEditDelete() => SelectedBuyer != null;

        [RelayCommand(CanExecute = nameof(CanEditDelete))]
        private async Task DeleteBuyerAsync()
        {
            if (SelectedBuyer == null || SelectedBuyer.Kupac == "Gradjani")
                return;

            bool? result = ConfirmDeleteRequested?.Invoke(SelectedBuyer.Kupac);

            if (result == true)
            {
                using var db = new AppDbContext();

                var kupacDb = await db.Kupci.FirstOrDefaultAsync(
                    k => k.IdKupca == SelectedBuyer.IdKupca);

                if (kupacDb != null)
                {
                    db.Kupci.Remove(kupacDb);
                    await db.SaveChangesAsync();

                    Buyers.Remove(SelectedBuyer);
                    FilterItems(SearchText);
                    SelectedBuyer = BuyersFilter?.FirstOrDefault();
                }
            }
        }

        // ============================================================
        // UČITAVANJE PODATAKA
        // ============================================================

        public async Task InitializeAsync()
        {
            await Task.WhenAll(LoadBuyersAsync(), LoadFirmaAsync());
        }

        public async Task LoadBuyersAsync()
        {
            try
            {
                using var db = new AppDbContext();

                var buyers = await db.Kupci.AsNoTracking()
                    .OrderBy(k => k.Kupac)
                    .ToListAsync();

                Buyers.Clear();
                BuyersFilter?.Clear();

                foreach (var b in buyers)
                {
                    Buyers.Add(b);
                    BuyersFilter?.Add(b);
                }

                FilterItems(SearchText);
                SelectedBuyer = BuyersFilter?.FirstOrDefault();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        public async Task LoadFirmaAsync()
        {
            try
            {
                using var db = new AppDbContext();

                Firma = await db.Firma.AsNoTracking().FirstOrDefaultAsync();
                OnPropertyChanged(nameof(Firma));
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        // ============================================================
        // RAČUNI KUPCA
        // ============================================================

        public async Task LoadReceiptsAsync(TblKupci kupac)
        {
            if (kupac == null)
                return;

            try
            {
                using var db = new AppDbContext();

                var query = db.Racuni.AsNoTracking()
                    .Where(r => r.Kupac == kupac.Kupac);

                var receipts = await query.OrderBy(r => r.BrojRacuna)
                    .Select(r => new TblRacuni
                    {
                        BrojRacuna = r.BrojRacuna,
                        Kupac = r.Kupac,
                        BrojFiskalnogRacuna = r.BrojFiskalnogRacuna,
                        Datum = r.Datum,
                        NacinPlacanja = r.NacinPlacanja,
                        PorezNaPotrosnjuStopa = r.PorezNaPotrosnjuStopa,

                        RadnikName = db.Radnici
                            .Where(rad => rad.IdRadnika.ToString() == r.Radnik)
                            .Select(rad => rad.Radnik)
                            .FirstOrDefault() ?? string.Empty

                    }).ToListAsync();

                await db.Database.OpenConnectionAsync();

                var connection = (SqliteConnection)db.Database.GetDbConnection();

                connection.CreateFunction<decimal?, decimal?, long>(
                    "caupo_line_cents",
                    (quantity, price) => checked((long)(
                        RacunStavka.CalculateTotalAmount(
                            quantity ?? 0m, price ?? 0m) * 100m)),
                    isDeterministic: true);

                using var command = connection.CreateCommand();

                command.CommandText = @"
                    SELECT r.BrojRacuna,
                           COALESCE(SUM(caupo_line_cents(s.Kolicina, s.Cijena)), 0)
                    FROM tblRacuni r
                    INNER JOIN tblRacunStavke s ON s.BrojRacuna = r.BrojRacuna
                    WHERE r.Kupac IS $kupac
                    GROUP BY r.BrojRacuna;";

                command.Parameters.AddWithValue(
                    "$kupac", (object?)kupac.Kupac ?? DBNull.Value);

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

                Receipts.Clear();

                foreach (var r in receipts)
                    Receipts.Add(r);

                SelectedReceipt = Receipts.FirstOrDefault();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        public async Task LoadReceiptItemsAsync(TblRacuni racun)
        {
            if (racun == null)
                return;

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
                Debug.WriteLine("[KUPCI] LoadReceiptItemsAsync: " + ex);

                if (!ReferenceEquals(SelectedReceipt, racun))
                    return;

                ReceiptItems.Clear();

                var popup = new MyMessageBox
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };

                popup.MessageTitle.Text = "GREŠKA";
                popup.MessageText.Text = "Greška pri učitavanju stavki računa.\n\n" + ex.Message;
                popup.ShowDialog();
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
            var vm = new BuyerPopupViewModel(kupac);

            var window = new BuyerPopup
            {
                DataContext = vm
            };

            var tcs = new TaskCompletionSource<bool>();

            vm.CloseRequested += (s, result) =>
            {
                tcs.SetResult(result);
                window.Close();
            };

            window.ShowDialog();

            if (tcs.Task.Result)
            {
                using var db = new AppDbContext();

                if (kupac == null)
                {
                    db.Kupci.Add(vm.Model);
                    await db.SaveChangesAsync();

                    Buyers.Add(vm.Model);
                }
                else
                {
                    db.Kupci.Update(vm.Model);
                    await db.SaveChangesAsync();

                    var index = Buyers.IndexOf(kupac);
                    Buyers[index] = vm.Model;
                }

                SelectedBuyer = vm.Model;
                return true;
            }

            return false;
        }

        private async Task DeleteSelectedBuyerAsync()
        {
            if (SelectedBuyer == null || SelectedBuyer.Kupac == "Gradjani")
            {
                Debug.WriteLine("DeleteSelectedBuyerAsync: SelectedBuyer je null,ili Gradjani  izlazim.");
                return;
            }

            Debug.WriteLine("DeleteSelectedBuyerAsync: Pokušavam obrisati kupca: " + SelectedBuyer.Kupac);

            YesNoPopup myMessageBox = new YesNoPopup();

            myMessageBox.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            myMessageBox.MessageTitle.Text = "POTVRDA BRISANJA";
            myMessageBox.MessageText.Text = "Da li ste sigurni da želite obrisati kupca :" +
                Environment.NewLine + SelectedBuyer.Kupac + " ?";

            myMessageBox.ShowDialog();

            Debug.WriteLine("DeleteSelectedBuyerAsync: Kliknuo = " + myMessageBox.Kliknuo);

            if (myMessageBox.Kliknuo == "Da")
            {
                try
                {
                    using var db = new AppDbContext();

                    Debug.WriteLine("DeleteSelectedBuyerAsync: Tražim kupca u bazi sa Id = " +
                        SelectedBuyer.IdKupca);

                    var kupacDb = await db.Kupci.FirstOrDefaultAsync(
                        k => k.IdKupca == SelectedBuyer.IdKupca);

                    if (kupacDb == null)
                    {
                        Debug.WriteLine("DeleteSelectedBuyerAsync: Kupac nije pronađen u bazi!");
                        return;
                    }

                    db.Kupci.Remove(kupacDb);
                    var changes = await db.SaveChangesAsync();

                    Debug.WriteLine("DeleteSelectedBuyerAsync: Broj izbrisanih zapisa iz baze: " + changes);

                    Buyers.Remove(SelectedBuyer);
                    BuyersFilter?.Remove(SelectedBuyer);

                    Debug.WriteLine("DeleteSelectedBuyerAsync: Kupac uklonjen iz ObservableCollection.");

                    SelectedBuyer = Buyers.FirstOrDefault();

                    Debug.WriteLine("DeleteSelectedBuyerAsync: Novi SelectedBuyer = " +
                        (SelectedBuyer?.Kupac ?? "null"));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("DeleteSelectedBuyerAsync: Exception = " + ex);
                }
            }
            else
            {
                Debug.WriteLine("DeleteSelectedBuyerAsync: Korisnik je odustao od brisanja.");
            }
        }

        public event EventHandler<string?>? ErrorOccurred;

        protected virtual void OnErrorOccurred(string? message)
        {
            ErrorOccurred?.Invoke(this, message);
        }

        // ============================================================
        // PRETRAGA
        // ============================================================

        public void FilterItems(string? searchtext)
        {
            Debug.WriteLine("Okida search");

            var lowerSearch = (searchtext ?? string.Empty).ToLower();

            var filtered = Buyers.Where(a =>
                (a.JIB?.ToString() ?? string.Empty).ToLower().Contains(lowerSearch) ||
                (a.Kupac?.ToString() ?? string.Empty).ToLower().Contains(lowerSearch) ||
                (a.PDV?.ToString() ?? string.Empty).ToLower().Contains(lowerSearch) ||
                (a.Mjesto?.ToString() ?? string.Empty).ToLower().Contains(lowerSearch))
                .ToList();

            BuyersFilter = new ObservableCollection<DatabaseTables.TblKupci>(filtered);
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
                var popup = new MyMessageBox
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };

                popup.MessageTitle.Text = "FAKTURA";
                popup.MessageText.Text = "Stavke odabranog računa nisu učitane.";
                popup.ShowDialog();
                return;
            }

            var neispravnaStavka = stavkeFakture.FirstOrDefault(x =>
                !x.PoreskaStopaPostotak.HasValue || x.PoreskaStopaPostotak.Value < 0m);

            if (neispravnaStavka != null)
            {
                var popup = new MyMessageBox
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };

                popup.MessageTitle.Text = "GREŠKA";
                popup.MessageText.Text =
                    $"Nije pronađena ispravna poreska stopa za artikl " +
                    $"'{neispravnaStavka.ArtiklNormativ}'.\n\n" +
                    "Provjerite poreske stope u podešavanjima.";

                popup.ShowDialog();
                return;
            }

            if (stavkeFakture.Any(x => x.PorezNaPotrosnju) &&
                (!racun.PorezNaPotrosnjuStopa.HasValue || racun.PorezNaPotrosnjuStopa.Value < 0m))
            {
                var popup = new MyMessageBox
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };

                popup.MessageTitle.Text = "GREŠKA";
                popup.MessageText.Text = "Na računu nedostaje ispravna stopa poreza na potrošnju.";
                popup.ShowDialog();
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
            totalRow1.Cells.Add(CreateTotalCell(ukupanIznos.ToString("F2") + " KM ", TextAlignment.Right));

            TableRow totalRow2 = new TableRow();
            totalGroup.Rows.Add(totalRow2);

            totalRow2.Cells.Add(CreateTotalCell("", TextAlignment.Right));
            totalRow2.Cells.Add(CreateTotalCell("Ukupno PDV :", TextAlignment.Center, true));
            totalRow2.Cells.Add(CreateTotalCell(pdvIznos.ToString("F2") + " KM ", TextAlignment.Right));

            TableRow totalRow3 = new TableRow();
            totalGroup.Rows.Add(totalRow3);

            totalRow3.Cells.Add(CreateTotalCell("", TextAlignment.Right));
            totalRow3.Cells.Add(CreateTotalCell("UKUPNO ZA PLAĆANJE:", TextAlignment.Center, true));
            totalRow3.Cells.Add(CreateTotalCell(ukupnoZaPlacanje.ToString("F2") + " KM ", TextAlignment.Right, true));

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

                    printDlg.PrintDocument(
                        idpSource.DocumentPaginator, "Faktura br. " + brojFakture);
                }
            }
            catch (Exception ex)
            {
                var popup = new MyMessageBox
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };

                popup.MessageTitle.Text = "GREŠKA";
                popup.MessageText.Text = $"Greška pri štampanju: {ex.Message}";
                popup.ShowDialog();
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

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}