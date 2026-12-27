using Caupo.Fiscal.Common;
using Caupo.Helpers;
using Caupo.ViewModels;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Views
{
    public partial class ReceiptsPage : UserControl
    {
        private bool _operationInProgress;

        public ReceiptsPage()
        {
            DataContext = new ReceiptsViewModel();

            InitializeComponent();
        }

        // ============================================================
        // INDIKATOR IZVRŠAVANJA OPERACIJE
        // ============================================================

        private async Task ExecuteOperationAsync(string message, string logPrefix, Func<Task> operation)
        {
            if (_operationInProgress)
                return;

            _operationInProgress = true;

            try
            {
                MainContent.IsEnabled = false;
                OperationText.Text = message;
                OperationOverlay.Visibility = Visibility.Visible;

                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);

                await operation();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[{logPrefix}] Greška: {ex}");

                ShowMessage("GREŠKA", ex.Message);
            }
            finally
            {
                OperationOverlay.Visibility = Visibility.Collapsed;
                MainContent.IsEnabled = true;

                _operationInProgress = false;
            }
        }

        // ============================================================
        // ZATVARANJE
        // ============================================================

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_operationInProgress)
                return;

            var page = new HomePage
            {
                DataContext = new HomeViewModel()
            };

            PageNavigator.NavigateWithFade(page);
        }

        // ============================================================
        // SELECTION
        // ============================================================

        private void ListaRacuna_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_operationInProgress)
            {
                e.Handled = true;
                return;
            }

            DependencyObject? source = e.OriginalSource as DependencyObject;

            while (source != null && source is not DataGridRow)
                source = VisualTreeHelper.GetParent(source);

            if (source is DataGridRow row && !row.IsSelected)
            {
                row.IsSelected = true;
                ListaRacuna.SelectedItem = row.Item;
                ListaRacuna.CurrentItem = row.Item;
            }
        }

        private async void ListaRacuna_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not DataGrid dataGrid)
                return;

            if (dataGrid.SelectedItem is not TblRacuni selectedItem)
                return;

            if (DataContext is not ReceiptsViewModel viewModel)
                return;

            viewModel.SelectedReceipt = selectedItem;

            await viewModel.LoadReceiptItems(selectedItem);

            viewModel.SearchText = "";

            dataGrid.ScrollIntoView(dataGrid.SelectedItem);
        }

        private async void ReceiptSearchBar_SuggestionSelected(object? sender, Caupo.UserControls.SearchSuggestionSelectedEventArgs e)
        {
            if (_operationInProgress)
                return;

            if (e.Suggestion.Item is not TblRacuni receipt)
                return;

            if (DataContext is not ReceiptsViewModel vm)
                return;

            vm.SelectedReceipt = receipt;

            await vm.LoadReceiptItems(receipt);

            if (ReferenceEquals(vm.SelectedReceipt, receipt))
            {
                ReceiptSearchBar.SearchText = string.Empty;
                vm.SearchText = string.Empty;
            }

            ListaRacuna.ScrollIntoView(receipt);
        }

        // ============================================================
        // PONOVNI ISPIS
        // ============================================================

        private async void BtnReprint_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ReceiptsViewModel viewModel)
                return;

            await ExecuteOperationAsync("Štampam račun...", "REPRINT", async () =>
            {
                FiscalResult result = await viewModel.PonovoStampajAsync();

                Debug.WriteLine($"[REPRINT] Success={result.Success}, Fiscalized={result.Fiscalized}, Saved={result.SavedToDatabase}, Printed={result.Printed}");

                if (!result.Success)
                {
                    ShowMessage("GREŠKA", result.ErrorMessage ?? "Ponovna štampa računa nije uspjela.");
                    return;
                }

                if (!result.Printed)
                    ShowMessage("UPOZORENJE", "Račun nije isprintan.");
            });
        }

        // ============================================================
        // KOPIJA RAČUNA
        // ============================================================

        private async void BtnDuplicate_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ReceiptsViewModel viewModel)
                return;

            await ExecuteOperationAsync("Izdajem kopiju računa...", "COPY", async () =>
            {
                FiscalResult result = await viewModel.IzdajKopijuAsync();

                Debug.WriteLine($"[COPY] Success={result.Success}, Fiscalized={result.Fiscalized}, Saved={result.SavedToDatabase}, Printed={result.Printed}");

                if (!result.Success)
                {
                    ShowMessage("GREŠKA", result.ErrorMessage ?? "Kopija računa nije izdata.");
                    return;
                }

                string? warning = BuildFiscalWarning(result);

                if (!string.IsNullOrWhiteSpace(warning))
                    ShowMessage("UPOZORENJE", warning);
            });
        }

        // ============================================================
        // STORNO / REFUND
        // ============================================================

        private async void BtnStorno_Click(object sender, RoutedEventArgs e)
        {
            if (_operationInProgress || DataContext is not ReceiptsViewModel viewModel)
                return;

            if (viewModel.SelectedReceipt == null)
            {
                ShowMessage("GREŠKA", "Nije odabran račun.");
                return;
            }

            TblRacuni selectedItem = viewModel.SelectedReceipt;

            await ExecuteOperationAsync("Storniram račun...", "REFUND", async () =>
            {
                FiscalResult result = await viewModel.StornirajRacunAsync();

                Debug.WriteLine($"[REFUND] Success={result.Success}, Fiscalized={result.Fiscalized}, Saved={result.SavedToDatabase}, Printed={result.Printed}");

                if (!result.Success)
                {
                    ShowMessage("GREŠKA", result.ErrorMessage ?? "Storno računa nije uspio.");
                    return;
                }

                string? warning = BuildFiscalWarning(result);

                if (!string.IsNullOrWhiteSpace(warning))
                    ShowMessage("UPOZORENJE", warning);

                await viewModel.LoadReceiptsAsync(selectedItem);

                if (viewModel.SelectedReceipt != null)
                    ListaRacuna.ScrollIntoView(viewModel.SelectedReceipt);
            });
        }

        // ============================================================
        // NAKNADNA FISKALIZACIJA
        // ============================================================

        private async void BtnFiscalizeNow_Click(object sender, RoutedEventArgs e)
        {
            if (_operationInProgress || DataContext is not ReceiptsViewModel viewModel)
                return;

            if (viewModel.SelectedReceipt == null)
            {
                ShowMessage("GREŠKA", "Nije odabran račun.");
                return;
            }

            TblRacuni selectedItem = viewModel.SelectedReceipt;

            await ExecuteOperationAsync("Fiskalizujem račun...", "HR MANUAL FISCALIZATION", async () =>
            {
                FiscalResult result = await viewModel.NaknadnoFiskalizujAsync();

                Debug.WriteLine($"[HR MANUAL FISCALIZATION] Success={result.Success}, Fiscalized={result.Fiscalized}, Saved={result.SavedToDatabase}, FiscalNumber={result.FiscalNumber}");

                if (!result.Success || !result.Fiscalized)
                {
                    ShowMessage("NAKNADNA FISKALIZACIJA",
                        result.ErrorMessage ?? "Račun trenutno nije fiskalizovan.\n\nCaupo će automatski nastaviti pokušavati.");

                    return;
                }

                await viewModel.LoadReceiptsAsync(selectedItem);

                if (viewModel.SelectedReceipt != null)
                    ListaRacuna.ScrollIntoView(viewModel.SelectedReceipt);

                ShowMessage("NAKNADNA FISKALIZACIJA",
                    $"Račun je uspješno fiskalizovan.\n\nJIR:\n{result.FiscalNumber}");
            });
        }

        // ============================================================
        // PREKINI NAKNADNU FISKALIZACIJU
        // ============================================================

        private async void BtnMarkImpossible_Click(object sender, RoutedEventArgs e)
        {
            if (_operationInProgress || DataContext is not ReceiptsViewModel viewModel)
                return;

            if (!viewModel.CanMarkImpossible)
            {
                ShowMessage("Fiskalizacija računa", "Odabrani račun nije moguće ukloniti iz naknadne fiskalizacije.");
                return;
            }

            var popup = new CroatiaImpossiblePopup
            {
                Owner = Window.GetWindow(this)
            };

            bool? result = popup.ShowDialog();

            if (result != true || popup.ConfirmedWorker == null)
                return;

            var selectedReceipt = viewModel.SelectedReceipt;
            var confirmedWorker = popup.ConfirmedWorker;

            await ExecuteOperationAsync("Mijenjam status računa...", "HR MARK IMPOSSIBLE", async () =>
            {
                FiscalResult fiscalResult = await viewModel.MarkImpossibleAsync(confirmedWorker);

                if (!fiscalResult.Success)
                {
                    ShowMessage("Fiskalizacija računa", fiscalResult.ErrorMessage ?? "Promjena statusa računa nije uspjela.");
                    return;
                }

                ShowMessage("Fiskalizacija računa", "Dalji pokušaji fiskalizacije ovog računa su prekinuti.");

                await viewModel.LoadReceiptsAsync(selectedReceipt);
            });
        }

        // ============================================================
        // MESSAGE BOX
        // ============================================================

        private void ShowMessage(string title, string message)
        {
            OperationOverlay.Visibility = Visibility.Collapsed;

            var myMessageBox = new MyMessageBox
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            myMessageBox.MessageTitle.Text = title;
            myMessageBox.MessageText.Text = message;

            myMessageBox.ShowDialog();

            if (_operationInProgress)
                OperationOverlay.Visibility = Visibility.Visible;
        }

        // ============================================================
        // FISCAL RESULT UPOZORENJA
        // ============================================================

        private static string? BuildFiscalWarning(FiscalResult result)
        {
            var warnings = new List<string>();

            if (!result.Fiscalized)
                warnings.Add("Fiskalizacija nije potvrđena.");

            if (!result.SavedToDatabase)
                warnings.Add("Račun nije spremljen u lokalnu bazu.");

            if (!result.Printed)
                warnings.Add("Račun nije isprintan.");

            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                warnings.Add(result.ErrorMessage);

            if (warnings.Count == 0)
                return null;

            return string.Join(Environment.NewLine, warnings.Distinct());
        }
    }
}