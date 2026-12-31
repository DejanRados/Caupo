using Caupo.Data;
using Caupo.Helpers;
using Caupo.Properties;
using Caupo.ViewModels;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Views
{
    public partial class BuyersPage : UserControl
    {
        private readonly BuyersViewModel _viewModel;
        private bool _initialized;

        private static bool IsSerbia => Settings.Default.Country == "Srbija";
        private static bool IsCroatia => Settings.Default.Country == "Hrvatska";

        private static string TaxIdLabel => Settings.Default.Country switch
        {
            "Srbija" => "PIB",
            "Hrvatska" => "OIB",
            _ => "JIB"
        };

        private static string PdvLabel => IsCroatia ? "PDV ID" : "PDV broj";

        public BuyersPage()
        {
            InitializeComponent();

            _viewModel = new BuyersViewModel();
            DataContext = _viewModel;

            _viewModel.OpenBuyerPopupRequested += OpenBuyerPopup;
            _viewModel.ConfirmDeleteRequested += ShowDeletePopup;
        }

        // ============================================================
        // UČITAVANJE
        // ============================================================

        private async void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            TaxIdDetailLabel.Text = TaxIdLabel;
            TaxIdColumn.Header = TaxIdLabel;

            PdvNumberColumn.Header = PdvLabel;
            PdvNumberDetailLabel.Text = PdvLabel;

            PdvNumberColumn.Visibility = IsSerbia ? Visibility.Collapsed : Visibility.Visible;
            PdvNumberDetail.Visibility = IsSerbia ? Visibility.Collapsed : Visibility.Visible;

            JbkjsColumn.Visibility = IsSerbia ? Visibility.Visible : Visibility.Collapsed;
            JbkjsDetails.Visibility = IsSerbia ? Visibility.Visible : Visibility.Collapsed;

            if (_initialized)
                return;

            _initialized = true;

            await _viewModel.InitializeAsync();
        }

        // ============================================================
        // PRETRAGA KUPACA
        // ============================================================

        private void BuyerSearchBar_SuggestionSelected(object? sender, Caupo.UserControls.SearchSuggestionSelectedEventArgs e)
        {
            if (e.Suggestion.Item is not TblKupci buyer)
                return;

            BuyerSearchBar.SearchText = string.Empty;
            _viewModel.SearchText = string.Empty;

            _viewModel.SelectedBuyer = buyer;

            if (ListaKupaca.Items.Contains(buyer))
                ListaKupaca.ScrollIntoView(buyer);
        }

        // ============================================================
        // ODABIR KUPCA
        // ============================================================

        private void ListaKupaca_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ListaKupaca.SelectedItem is TblKupci buyer)
            {
                _viewModel.SelectedBuyer = buyer;
                ListaKupaca.ScrollIntoView(buyer);
            }
        }

        // ============================================================
        // ODABIR RAČUNA
        // ============================================================

        private void ListaRacuna_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ListaRacuna.SelectedItem is TblRacuni receipt)
            {
                _viewModel.SelectedReceipt = receipt;
                ListaRacuna.ScrollIntoView(receipt);
            }
        }

        // ============================================================
        // POTVRDA BRISANJA KUPCA
        // ============================================================

        private bool? ShowDeletePopup(string buyerName)
        {
            MainContent.Effect = new BlurEffect { Radius = 8 };

            try
            {
                var popup = new YesNoPopup
                {
                    Owner = Window.GetWindow(this),
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                };

                popup.MessageTitle.Text = "POTVRDA BRISANJA";
                popup.MessageText.Text = $"Da li ste sigurni da želite obrisati kupca:\n{buyerName}?";

                popup.ShowDialog();

                return popup.Kliknuo == "Da";
            }
            finally
            {
                MainContent.Effect = null;
            }
        }

        // ============================================================
        // DODAVANJE I IZMJENA KUPCA
        // ============================================================

        private TblKupci? OpenBuyerPopup(TblKupci? buyer)
        {
            var vm = new BuyerPopupViewModel(buyer);

            var popup = new BuyerPopup
            {
                DataContext = vm,
                Owner = Window.GetWindow(this)
            };

            TblKupci? resultBuyer = null;

            vm.CloseRequested += (_, result) =>
            {
                if (result)
                    resultBuyer = vm.Model;

                popup.Close();
            };

            MainContent.Effect = new BlurEffect { Radius = 8 };

            try
            {
                popup.ShowDialog();
                return resultBuyer;
            }
            finally
            {
                MainContent.Effect = null;
            }
        }

        // ============================================================
        // EXCEL - IZVOZ KUPACA
        // ============================================================

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
                FileName = "Kupci.xlsx"
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                SaveExcelFile(dialog.FileName);

                ShowMessage("IZVOZ U EXCEL", "Izvoz kupaca je uspješno završen.");
            }
            catch (Exception ex)
            {
                ShowMessage("GREŠKA", ex.Message);
            }
        }

        private void SaveExcelFile(string filePath)
        {
            using var workbook = new XLWorkbook();

            var sheet = workbook.Worksheets.Add("Kupci");

            string[] headers =
            {
                "ID",
                "Kupac",
                "Adresa",
                "Mjesto",
                TaxIdLabel,
                IsSerbia ? "JBKJS" : PdvLabel
            };

            for (int column = 0; column < headers.Length; column++)
                sheet.Cell(1, column + 1).Value = headers[column];

            sheet.Column(5).Style.NumberFormat.Format = "@";
            sheet.Column(6).Style.NumberFormat.Format = "@";

            int row = 2;

            foreach (var buyer in _viewModel.Buyers)
            {
                sheet.Cell(row, 1).Value = buyer.IdKupca;
                sheet.Cell(row, 2).Value = buyer.Kupac ?? string.Empty;
                sheet.Cell(row, 3).Value = buyer.Adresa ?? string.Empty;
                sheet.Cell(row, 4).Value = buyer.Mjesto ?? string.Empty;
                sheet.Cell(row, 5).Value = buyer.JIB ?? string.Empty;

                sheet.Cell(row, 6).Value = IsSerbia
                    ? buyer.JBKJS ?? string.Empty
                    : buyer.PDV ?? string.Empty;

                row++;
            }

            sheet.Row(1).Style.Font.Bold = true;
            sheet.Columns().AdjustToContents();

            workbook.SaveAs(filePath);
        }

        // ============================================================
        // EXCEL - UVOZ KUPACA
        // ============================================================

        private async void BtnImport_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx"
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                int count = await ImportExcelToSQLiteAsync(dialog.FileName);

                await _viewModel.LoadBuyersAsync();

                ShowMessage("UVOZ EXCEL", $"Uvezeno kupaca: {count}.");
            }
            catch (Exception ex)
            {
                ShowMessage("GREŠKA", ex.Message);
            }
        }

        public async Task<int> ImportExcelToSQLiteAsync(string excelFilePath)
        {
            using var workbook = new XLWorkbook(excelFilePath);

            var sheet = workbook.Worksheets.First();

            int jbkjsColumn = 0;

            if (IsSerbia)
            {
                if (string.Equals(sheet.Cell(1, 6).GetString().Trim(), "JBKJS", StringComparison.OrdinalIgnoreCase))
                    jbkjsColumn = 6;
                else if (string.Equals(sheet.Cell(1, 7).GetString().Trim(), "JBKJS", StringComparison.OrdinalIgnoreCase))
                    jbkjsColumn = 7;
            }

            using var db = new AppDbContext();

            var existingBuyers = await db.Kupci.AsNoTracking().ToListAsync();

            var identifiers = existingBuyers
                .Where(x => !BuyerPopupViewModel.IsCitizen(x.Kupac))
                .Select(BuyersViewModel.GetBuyerFiscalId)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToHashSet(StringComparer.Ordinal);

            var newBuyers = new List<TblKupci>();

            foreach (var row in sheet.RowsUsed().Skip(1))
            {
                string name = row.Cell(2).GetString().Trim();
                string address = row.Cell(3).GetString().Trim();
                string city = row.Cell(4).GetString().Trim();
                string jib = row.Cell(5).GetString().Trim();
                string pdv = IsSerbia ? string.Empty : row.Cell(6).GetString().Trim();
                string jbkjs = jbkjsColumn > 0 ? row.Cell(jbkjsColumn).GetString().Trim() : string.Empty;

                if (name.Length == 0 && address.Length == 0 && city.Length == 0 &&
                    jib.Length == 0 && pdv.Length == 0 && jbkjs.Length == 0)
                    continue;

                // Sistemski kupac već postoji u Caupu.
                if (BuyerPopupViewModel.IsCitizen(name))
                    continue;

                var buyer = new TblKupci
                {
                    Kupac = name,
                    Adresa = address,
                    Mjesto = city,
                    JIB = jib,
                    PDV = pdv,
                    JBKJS = jbkjs
                };

                string? error = BuyerPopupViewModel.Validate(buyer);

                if (error != null)
                {
                    throw new InvalidOperationException(
                        $"Excel red {row.RowNumber()} - {name}\n\n{error}");
                }

                string fiscalId = BuyersViewModel.GetBuyerFiscalId(buyer);

                if (!identifiers.Add(fiscalId))
                    continue;

                newBuyers.Add(buyer);
            }

            if (newBuyers.Count > 0)
            {
                await db.Kupci.AddRangeAsync(newBuyers);
                await db.SaveChangesAsync();
            }

            return newBuyers.Count;
        }

        // ============================================================
        // LOGO FIRME
        // ============================================================

        private ImageSource? LoadLogoImage()
        {
            try
            {
                BitmapImage logo = new BitmapImage();

                logo.BeginInit();
                logo.UriSource = new Uri(Settings.Default.LogoUrl);
                logo.EndInit();

                return logo;
            }
            catch
            {
                return null;
            }
        }

        // ============================================================
        // ŠTAMPANJE FAKTURE
        // ============================================================

        private void BtnFaktura_Click(object sender, RoutedEventArgs e)
        {
            var receipt = _viewModel.SelectedReceipt;
            var buyer = _viewModel.SelectedBuyer;
            var firma = _viewModel.Firma;

            if (receipt == null || buyer == null || firma == null)
                return;

            _viewModel.PrintFaktura(
                _viewModel.ReceiptItems,
                firma.NazivFirme ?? string.Empty,
                firma.Adresa ?? string.Empty,
                firma.Grad ?? string.Empty,
                firma.JIB ?? string.Empty,
                firma.PDV ?? string.Empty,
                firma.ZiroRacun ?? string.Empty,
                buyer,
                receipt.BrojRacuna.ToString(),
                receipt.BrojFiskalnogRacuna ?? string.Empty,
                DateTime.Now,
                receipt.NacinPlacanjaName ?? string.Empty,
                LoadLogoImage());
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

        // ============================================================
        // ZATVARANJE STRANICE
        // ============================================================

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            var page = new HomePage
            {
                DataContext = new HomeViewModel()
            };

            PageNavigator.NavigateWithFade(page);
        }
    }
}