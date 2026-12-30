using Caupo.Helpers;
using Caupo.Licensing;
using Caupo.Licensing.Models;
using Caupo.Services;
using Caupo.ViewModels;
using Microsoft.Web.WebView2.Core;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LicenseManager = Caupo.Licensing.LicenseManager;

namespace Caupo.Views
{
    public partial class SettingsPage : UserControl
    {
        private bool _initializingCashRegisterType;
        private KitchenKeyboardService? _temporaryKeyboardService;
        private KitchenKeyboardService? _selectionService;

        public SettingsPage()
        {
            InitializeComponent();
            DataContext = new SettingsViewModel();
            InitializeCashRegisterType();
            UpdateKitchenKeyboardStatus();
            Unloaded += SettingsPage_Unloaded;
        }

        #region Kitchen keyboard

        private void UpdateKitchenKeyboardStatus()
        {
            bool configured = !string.IsNullOrWhiteSpace(Properties.Settings.Default.KitchenKeyboardId);
            txtKitchenKeyboardStatus.Text = configured ? "Odabrana" : "Nije odabrana";
            btnRemoveKitchenKeyboard.IsEnabled = configured;
            btnSelectKitchenKeyboard.Content = configured ? "Promijeni tastaturu" : "Odaberi tastaturu";
        }

        private void SelectKitchenKeyboard_Click(object sender, RoutedEventArgs e)
        {
            if (_selectionService != null) return;

            Window? window = Window.GetWindow(this);
            if (window == null) return;

            try
            {
                KitchenKeyboardService? service = KitchenKeyboardService.Active;

                if (service == null)
                {
                    _temporaryKeyboardService = new KitchenKeyboardService();
                    _temporaryKeyboardService.Start(window);
                    service = _temporaryKeyboardService;
                }

                _selectionService = service;
                _selectionService.KeyboardDetected += KitchenKeyboard_Detected;
                _selectionService.BeginKeyboardSelection();

                txtKitchenKeyboardStatus.Text = "Pritisnite F1...";
                btnSelectKitchenKeyboard.IsEnabled = false;
                btnRemoveKitchenKeyboard.IsEnabled = false;
            }
            catch (Exception ex)
            {
                EndKitchenKeyboardSelection();
                ShowSettingsMessage("Kuhinjska tastatura", "Nije moguće odabrati tastaturu. Provjerite je li priključena i pokušajte ponovo.\n\n" + ex.Message);
            }
        }

        private void KitchenKeyboard_Detected(object? sender, string identifier)
        {
            EndKitchenKeyboardSelection();

            var popup = new YesNoPopup
            {
                Owner = Window.GetWindow(this),
                PopupTitle = "Kuhinjska tastatura",
                PopupMessage = "Tastatura je prepoznata.\n\nŽelite li je koristiti za kuhinjski ekran?",
                ConfirmText = "Da",
                CancelText = "Ne"
            };

            if (popup.ShowDialog() == true)
            {
                Properties.Settings.Default.KitchenKeyboardId = identifier;
                Properties.Settings.Default.Save();
                KitchenKeyboardService.Active?.SetKeyboardIdentifier(identifier);
            }

            UpdateKitchenKeyboardStatus();
        }

        private void RemoveKitchenKeyboard_Click(object sender, RoutedEventArgs e)
        {
            if (_selectionService != null) return;

            Properties.Settings.Default.KitchenKeyboardId = string.Empty;
            Properties.Settings.Default.Save();
            KitchenKeyboardService.Active?.SetKeyboardIdentifier(string.Empty);
            UpdateKitchenKeyboardStatus();
        }

        private void EndKitchenKeyboardSelection()
        {
            if (_selectionService != null)
            {
                _selectionService.KeyboardDetected -= KitchenKeyboard_Detected;
                _selectionService.CancelKeyboardSelection();
                _selectionService = null;
            }

            if (_temporaryKeyboardService != null)
            {
                _temporaryKeyboardService.Dispose();
                _temporaryKeyboardService = null;
            }

            btnSelectKitchenKeyboard.IsEnabled = true;
            UpdateKitchenKeyboardStatus();
        }

        private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            EndKitchenKeyboardSelection();
            DisposeLicensing();
        }

        #endregion

        #region Cash register configuration

        private void InitializeCashRegisterType()
        {
            _initializingCashRegisterType = true;
            string currentType = CashRegisterConfigurationService.CashRegisterType;

            foreach (object item in cmbCashRegisterType.Items)
            {
                if (item is not ComboBoxItem comboItem) continue;

                string tag = comboItem.Tag?.ToString() ?? string.Empty;

                if (string.Equals(tag, currentType, StringComparison.OrdinalIgnoreCase))
                {
                    cmbCashRegisterType.SelectedItem = comboItem;
                    break;
                }
            }

            DbPathButton.Visibility = CashRegisterConfigurationService.IsSecondaryCashRegister
                ? Visibility.Visible : Visibility.Collapsed;

            UpdateCashRegisterStatus();
            _initializingCashRegisterType = false;
        }

        private void CashRegisterType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializingCashRegisterType) return;
            if (cmbCashRegisterType.SelectedItem is not ComboBoxItem selectedItem) return;

            string selectedType = selectedItem.Tag?.ToString() ?? CashRegisterConfigurationService.MainCashRegister;

            if (string.Equals(selectedType, CashRegisterConfigurationService.MainCashRegister, StringComparison.OrdinalIgnoreCase))
            {
                bool wasSecondary = CashRegisterConfigurationService.IsSecondaryCashRegister;

                DbPathButton.Visibility = Visibility.Collapsed;
                CashRegisterConfigurationService.SetMainCashRegister();
                UpdateDbPathInViewModel(DataFolderService.LocalDatabasePath);
                UpdateCashRegisterStatus();

                Debug.WriteLine("[SETTINGS] Izabrana glavna kasa.");
                if (wasSecondary) AskForRestart("Ovaj računar je sada podešen kao glavna kasa.");
                return;
            }

            DbPathButton.Visibility = Visibility.Visible;
            txtCashRegisterStatus.Text = "Kliknite „Pronađi“ za povezivanje s glavnom kasom.";
            Debug.WriteLine("[SETTINGS] Izabrana dodatna kasa - čekam povezivanje.");
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_trialActivationRunning) return;

            if (DataContext is SettingsViewModel vm && vm.InitialSetupCompleted != null)
            {
                ShowSettingsMessage("Caupo", "Prije nastavka rada popunite i spremite obavezne postavke.");
                return;
            }

            var page = new HomePage { DataContext = new HomeViewModel() };
            PageNavigator.NavigateWithFade(page);
        }

        private async void DbPathButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                DbPathButton.IsEnabled = false;
                txtCashRegisterStatus.Text = "Tražim glavnu kasu na mreži...";
                Debug.WriteLine("[SETTINGS] Tražim glavnu kasu...");

                MainCashRegisterInfo? main = await CashRegisterConfigurationService.FindAndConfigureSecondaryCashRegisterAsync(3000);

                if (main == null)
                {
                    txtCashRegisterStatus.Text = "Glavna kasa nije pronađena na mreži.";

                    ShowSettingsMessage("Caupo", "Glavna kasa nije pronađena na mreži.\n\n"
                        + "Provjerite je li glavna kasa uključena i jesu li oba računara povezana na istu mrežu.");
                    return;
                }

                UpdateDbPathInViewModel(main.DatabasePath);
                UpdateCashRegisterStatus();

                Debug.WriteLine("[SETTINGS] Dodatna kasa uspješno povezana.");
                Debug.WriteLine($"[SETTINGS] Glavna kasa: {main.MachineName}");
                Debug.WriteLine($"[SETTINGS] IP: {main.IpAddress}");
                Debug.WriteLine($"[SETTINGS] DbPath: {main.DatabasePath}");

                ShowSettingsMessage("Caupo", "Dodatna kasa je uspješno povezana s glavnom kasom.\n\n"
                    + $"Glavna kasa: {main.MachineName}\nPutanja baze: {main.DatabasePath}");

                AskForRestart("Ovaj računar je sada podešen kao dodatna kasa.");
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[SETTINGS] Greška pri povezivanju.", ex);
                txtCashRegisterStatus.Text = "Glavna kasa nije pronađena ili nije dostupna.";
                ShowSettingsMessage("Caupo", "Nije moguće povezati dodatnu kasu. Provjerite mrežu i pokušajte ponovo.");
            }
            finally
            {
                DbPathButton.IsEnabled = true;
            }
        }

        private void UpdateCashRegisterStatus()
        {
            if (CashRegisterConfigurationService.IsMainCashRegister)
            {
                txtCashRegisterStatus.Text = "Glavna kasa";
                return;
            }

            string dbPath = Properties.Settings.Default.DbPath?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(dbPath))
            {
                txtCashRegisterStatus.Text = "Dodatna kasa nije povezana.";
                return;
            }

            string machineName = ExtractMachineNameFromUncPath(dbPath);

            txtCashRegisterStatus.Text = string.IsNullOrWhiteSpace(machineName)
                ? "Dodatna kasa – povezana"
                : $"Dodatna kasa – povezana s {machineName}.";
        }

        private static string ExtractMachineNameFromUncPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return string.Empty;

            string trimmed = path.TrimStart('\\');
            int slashIndex = trimmed.IndexOf('\\');

            return slashIndex <= 0 ? string.Empty : trimmed.Substring(0, slashIndex);
        }

        private void AskForRestart(string message)
        {
            var popup = new YesNoPopup
            {
                Owner = Window.GetWindow(this),
                PopupTitle = "Caupo",
                PopupMessage = message + "\n\nZa primjenu promjena potrebno je ponovo pokrenuti Caupo.\n\nŽelite li ga sada ponovo pokrenuti?",
                ConfirmText = "Da",
                CancelText = "Ne"
            };

            if (popup.ShowDialog() == true) RestartCaupo();
        }

        private void RestartCaupo()
        {
            try
            {
                string? exePath = Environment.ProcessPath;

                if (string.IsNullOrWhiteSpace(exePath))
                    throw new InvalidOperationException("Nije moguće pronaći Caupo.exe.");

                var startInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true,
                    WorkingDirectory = AppContext.BaseDirectory
                };

                Process.Start(startInfo);
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[SETTINGS] Restart greška.", ex);
                ShowSettingsMessage("Caupo", "Zatvorite Caupo i ponovo ga pokrenite.");
            }
        }

        private void UpdateDbPathInViewModel(string databasePath)
        {
            if (DataContext is SettingsViewModel vm) vm.DbPath = databasePath;

            BindingExpression? binding = txtDBPath.GetBindingExpression(TextBox.TextProperty);
            binding?.UpdateTarget();
        }

        #endregion

        #region Licensing

        private LicenseManager? _licensingManager;
        private CustomerLicense? _localCustomerLicense;
        private int _localSubscriptionLicenseCount;
        private PaddleCustomer? _licensingCustomer;
        private string? _licensingTransactionId;
        private string? _licensingOperation;
        private bool _licensingBusy;
        private bool _licensingPaymentCompleted;
        private bool _licensingCheckoutInitializing;
        private bool _isTrialLicense;
        private bool _trialActivationRunning;
        private LicenseStorage.PendingTrialPurchase? _pendingTrialPurchase;
        private CancellationTokenSource? _licensingPollCts;

        private async void LicenciranjeTab_Selected(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, LicenciranjeTab) || _licensingManager != null) return;

            try
            {
                _licensingManager = new LicenseManager();
                await LoadLicensingAsync();
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[LICENSING] Inicijalizacija.", ex);
                LicenciranjePorukaText.Text = "Podaci o licenci trenutno nisu dostupni.";
            }
        }

        private async Task LoadLicensingAsync()
        {
            LicenseManager? manager = _licensingManager;
            if (manager == null || _licensingBusy) return;

            SetLicensingBusy(true);

            try
            {
                LicenseState local = manager.EvaluateLocal();
                _isTrialLicense = local.IsTrial;
                _pendingTrialPurchase = null;

                LicencaStatusText.Text = local.Status switch
                {
                    LicenseOperationalStatus.Active => "Važeća",
                    LicenseOperationalStatus.GracePeriod => "Potrebna obnova",
                    LicenseOperationalStatus.Expired => "Istekla",
                    LicenseOperationalStatus.Invalid => "Nevažeća",
                    LicenseOperationalStatus.ClockError => "Neispravan datum i vrijeme",
                    LicenseOperationalStatus.NotActivated => "Nije aktivirana",
                    _ => "Status nije dostupan"
                };
                LicencaIsticeText.Text = FormatLicenseDate(local.IsTrial ? local.GraceUntil : local.PaidUntil);
                LicencaPlanText.Text = local.IsTrial ? "Probna verzija" : "—";
                LicencaPretplataText.Text = local.IsTrial ? "Bez pretplate" : "—";
                LicencaPocetakText.Text = "—";
                LicencaPreostaloText.Text = "—";
                LicencaUredjajText.Text = "—";
                OstaleLicenceLista.ItemsSource = null;
                OstaleLicenceBrojText.Text = "—";

                _localCustomerLicense = null;
                _localSubscriptionLicenseCount = 0;
                OtkaziAutomatskuObnovuButton.IsEnabled = false;
                _licensingCustomer = null;

                int? selectedPlan = (DodatneLicencePlanCombo.SelectedItem as PaddlePlan)?.Id;
                DodatneLicencePlanCombo.ItemsSource = null;

                if (local.IsTrial)
                    UpdateTrialDisplay(local);

                if (!local.CanOperate || string.IsNullOrWhiteSpace(local.LicenseId))
                {
                    LicenciranjePorukaText.Text = local.Message;
                    return;
                }

                CustomerLicensesResponse response = await manager.GetCustomerLicensesAsync();
                if (!IsLoaded || !ReferenceEquals(manager, _licensingManager)) return;

                UpdateCustomerLicenses(local, response);

                if (local.IsTrial)
                    _pendingTrialPurchase = manager.GetPendingTrialPurchase();

                PaddleCatalogResponse catalog = await manager.GetCatalogAsync();
                if (!IsLoaded || !ReferenceEquals(manager, _licensingManager)) return;

                DodatneLicencePlanCombo.ItemsSource = catalog.Plans;

                if (_pendingTrialPurchase != null)
                {
                    DodatneLicencePlanCombo.SelectedItem = catalog.Plans.FirstOrDefault(x => x.Id == _pendingTrialPurchase.PlanId);
                    DodatneLicenceKolicinaText.Text = _pendingTrialPurchase.Quantity.ToString(CultureInfo.InvariantCulture);
                    DodatneLicenceObnovaCombo.SelectedIndex = _pendingTrialPurchase.Renewal == "subscription" ? 0 : 1;
                    LicenciranjePorukaText.Text = "Imate nezavršenu kupovinu. Možete je nastaviti.";
                }
                else
                {
                    DodatneLicencePlanCombo.SelectedItem = catalog.Plans.FirstOrDefault(x => x.Id == selectedPlan)
                        ?? catalog.Plans.FirstOrDefault();

                    LicenciranjePorukaText.Text = local.IsTrial ? local.Message : "Podaci o licencama su ažurirani.";
                }
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[LICENSING] Učitavanje.", ex);
                LicenciranjePorukaText.Text = "Nije moguće učitati podatke o licencama. Pokušajte ponovo kasnije.";
            }
            finally
            {
                SetLicensingBusy(false);
            }
        }

        private void UpdateTrialDisplay(LicenseState local)
        {
            LicencaPlanText.Text = "Probna verzija";
            LicencaPretplataText.Text = "Bez pretplate";
            LicencaIsticeText.Text = FormatLicenseDate(local.GraceUntil);
            LicencaUredjajText.Text = Environment.MachineName;

            LicencaPocetakText.Text = FormatLicenseDate(local.PaidUntil?.AddDays(-7));

            LicencaStatusText.Text = local.Status switch
            {
                LicenseOperationalStatus.Active => "Probna verzija aktivna",
                LicenseOperationalStatus.GracePeriod => "Probni period uskoro ističe",
                LicenseOperationalStatus.Expired => "Probni period istekao",
                _ => "Nevažeća"
            };

            LicencaStatusIcon.Foreground = local.Status switch
            {
                LicenseOperationalStatus.Active => System.Windows.Media.Brushes.ForestGreen,
                LicenseOperationalStatus.GracePeriod => System.Windows.Media.Brushes.DarkOrange,
                _ => System.Windows.Media.Brushes.IndianRed
            };

            if (local.GraceUntil.HasValue)
            {
                TimeSpan remaining = local.GraceUntil.Value - DateTimeOffset.UtcNow;

                LicencaPreostaloText.Text = remaining <= TimeSpan.Zero ? "Istekla"
                    : remaining.TotalDays >= 1 ? $"{(int)remaining.TotalDays} dana i {remaining.Hours} sati"
                    : remaining.TotalHours >= 1 ? $"{(int)remaining.TotalHours} sati i {remaining.Minutes} min"
                    : $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} min";
            }
        }

        private void UpdateCustomerLicenses(LicenseState local, CustomerLicensesResponse response)
        {
            _licensingCustomer = response.Customer;
            _localCustomerLicense = response.Licenses.FirstOrDefault(x =>
                string.Equals(x.LicensePublicId, local.LicenseId, StringComparison.OrdinalIgnoreCase));

            if (_localCustomerLicense == null)
                throw new InvalidOperationException("Nije moguće pronaći licencu ovog računara.");

            CustomerLicense current = _localCustomerLicense;
            CustomerLicenseSubscription? subscription = current.Subscription;

            _localSubscriptionLicenseCount = subscription == null ? 0 : response.Licenses.Count(x =>
                x.Subscription?.Id == subscription.Id);

            if (local.IsTrial)
            {
                UpdateTrialDisplay(local);

                if (!string.IsNullOrWhiteSpace(current.DeviceName))
                    LicencaUredjajText.Text = current.DeviceName;
            }
            else
            {
                LicencaPlanText.Text = current.Plan.Name;
                LicencaStatusText.Text = GetLicenseDisplayStatus(current);
                LicencaStatusIcon.Foreground = GetLicenseStatusBrush(current);
                LicencaIsticeText.Text = FormatServerDate(current.ExpiresAt);
                LicencaPocetakText.Text = FormatServerDate(current.PeriodStart);
                LicencaUredjajText.Text = string.IsNullOrWhiteSpace(current.DeviceName)
                    ? Environment.MachineName : current.DeviceName;

                LicencaPreostaloText.Text = "—";

                if (DateTimeOffset.TryParse(current.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset expiry))
                {
                    TimeSpan remaining = expiry - DateTimeOffset.UtcNow;
                    LicencaPreostaloText.Text = remaining <= TimeSpan.Zero ? "Istekla"
                        : $"{(int)Math.Ceiling(remaining.TotalDays)} dana";
                }

                LicencaPretplataText.Text = subscription == null ? "Ručna obnova"
                    : subscription.CancelAtPeriodEnd ? "Licenca se više neće automatski obnavljati"
                    : subscription.Status switch
                    {
                        "active" => "Automatska obnova aktivna",
                        "trialing" => "Pretplata u probnom periodu",
                        "past_due" => "Automatska obnova nije uspjela",
                        "canceled" => "Automatska obnova otkazana",
                        _ => "Status obnove nije dostupan"
                    };
            }

            ObnoviLicencuButton.Content = current.CanResubscribe ? "Uključi automatsku obnovu" : "Obnovi licencu";

            var others = response.Licenses.Where(x =>
                !string.Equals(x.LicensePublicId, local.LicenseId, StringComparison.OrdinalIgnoreCase)).ToList();

            OstaleLicenceLista.ItemsSource = others.Select(x => new
            {
                x.Plan,
                x.ExpiresDisplay,
                DisplayStatus = GetLicenseDisplayStatus(x),
                StatusBrush = GetLicenseStatusBrush(x),
                DeviceDescription = string.IsNullOrWhiteSpace(x.DevicePublicId)
                    ? "Nije aktivirana"
                    : string.IsNullOrWhiteSpace(x.DeviceName) ? "Nepoznat naziv kase" : x.DeviceName
            }).ToList();

            OstaleLicenceBrojText.Text = others.Count == 0 ? "Nemate drugih licenci."
                : $"Ostale licence: {others.Count} | Ukupno: {response.Licenses.Count}";

            UpdateLicensingButtons();
        }

        private static string GetLicenseDisplayStatus(CustomerLicense license)
        {
            if (DateTimeOffset.TryParse(license.ExpiresAt, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out DateTimeOffset expiry) && expiry <= DateTimeOffset.UtcNow)
                return "Istekla";

            return license.Status == "active" ? "Važeća" : "Nevažeća";
        }

        private static System.Windows.Media.Brush GetLicenseStatusBrush(CustomerLicense license) =>
            GetLicenseDisplayStatus(license) == "Važeća"
                ? System.Windows.Media.Brushes.ForestGreen : System.Windows.Media.Brushes.IndianRed;

        private async void OsvjeziLicenciranje_Click(object sender, RoutedEventArgs e) =>
            await LoadLicensingAsync();

        private async void OtvoriUpravljanjePlacanjima_Click(object sender, RoutedEventArgs e)
        {
            LicenseManager? manager = _licensingManager;

            if (manager == null || _isTrialLicense || _licensingBusy || _licensingCustomer == null
                || _licensingTransactionId != null) return;

            SetLicensingBusy(true);

            try
            {
                string url = await manager.GetBillingPortalUrlAsync();

                if (!IsLoaded || !ReferenceEquals(manager, _licensingManager)) return;

                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });

                LicenciranjePorukaText.Text = "Stranica za upravljanje plaćanjima je otvorena.";
            }
            catch (HttpRequestException ex)
            {
                string message = $"HTTP {(int?)ex.StatusCode}: {ex.Message}";
                Debug.WriteLine($"[LICENSING] Upravljanje plaćanjima: {message}");
                AuditLogService.WriteTechnical($"[LICENSING] Upravljanje plaćanjima: HTTP {(int?)ex.StatusCode}.", ex);
                ShowLicensingError("Nije moguće otvoriti stranicu za upravljanje plaćanjima. Pokušajte kasnije.");
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[LICENSING] Otvaranje plaćanja.", ex);
                ShowLicensingError("Upravljanje plaćanjima trenutno nije dostupno.");
            }
            finally
            {
                SetLicensingBusy(false);
            }
        }

        private async void OtkaziAutomatskuObnovu_Click(object sender, RoutedEventArgs e)
        {
            LicenseManager? manager = _licensingManager;
            CustomerLicenseSubscription? subscription = _localCustomerLicense?.Subscription;

            if (manager == null || _isTrialLicense || subscription == null || _licensingBusy
                || _licensingTransactionId != null || subscription.CancelAtPeriodEnd
                || subscription.Status is not ("active" or "past_due")) return;

            string scope = _localSubscriptionLicenseCount > 1
                ? $"Automatska obnova bit će isključena za svih {_localSubscriptionLicenseCount} licenci iz ove pretplate."
                : "Licencu ćete nakon isteka plaćenog perioda morati obnoviti ručno.";

            var popup = new YesNoPopup
            {
                Owner = Window.GetWindow(this),
                PopupTitle = "Caupo - Automatska obnova",
                PopupMessage = "Želite li isključiti automatsku obnovu?\n\n" + scope
                    + "\n\nSve plaćene licence možete koristiti do isteka plaćenog perioda.",
                ConfirmText = "Isključi obnovu",
                CancelText = "Odustani"
            };

            if (popup.ShowDialog() != true) return;

            SetLicensingBusy(true);

            try
            {
                LicenseApiClient.SubscriptionCancellationResponse result = await manager.CancelLocalSubscriptionAsync(subscription.Id);

                if (!IsLoaded || !ReferenceEquals(manager, _licensingManager)) return;

                SetLicensingBusy(false);
                await LoadLicensingAsync();

                if (IsLoaded)
                    LicenciranjePorukaText.Text = result.Status == "canceled"
                        ? "Automatska obnova je isključena. Licencu možete koristiti do isteka plaćenog perioda."
                        : "Automatska obnova je otkazana za sljedeći period. Vaša licenca ostaje važeća do isteka plaćenog perioda.";
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[LICENSING] Otkazivanje pretplate.", ex);
                ShowLicensingError("Otkazivanje automatske obnove nije potvrđeno.\n\n" + ex.Message);
            }
            finally
            {
                SetLicensingBusy(false);
            }
        }

        private async void ObnoviLicencu_Click(object sender, RoutedEventArgs e)
        {
            LicenseManager? manager = _licensingManager;
            CustomerLicense? license = _localCustomerLicense;

            if (manager == null || _isTrialLicense || license == null || _licensingBusy
                || _licensingTransactionId != null || (!license.CanRenew && !license.CanResubscribe)) return;

            SetLicensingBusy(true);

            try
            {
                string requestToken = LicenseApiClient.NewRequestToken();
                bool resubscribe = license.CanResubscribe;

                CheckoutResponse checkout = resubscribe
                    ? await manager.StartSubscriptionRenewalAsync(license.LicenseId, license.Plan.Id, requestToken)
                    : await manager.StartLicenseRenewalAsync(license.LicenseId, license.Plan.Id, requestToken);

                if (IsLoaded && ReferenceEquals(manager, _licensingManager))
                    await OpenLicensingCheckoutAsync(checkout, resubscribe ? "subscription_renewal" : "license_renewal");
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[LICENSING] Obnova.", ex);
                ShowLicensingError("Nije moguće pokrenuti obnovu licence.\n\n" + ex.Message);
            }
            finally
            {
                SetLicensingBusy(false);
            }
        }

        private async void KupiDodatneLicence_Click(object sender, RoutedEventArgs e)
        {
            LicenseManager? manager = _licensingManager;

            if (manager == null || _licensingBusy || _licensingTransactionId != null) return;

            SetLicensingBusy(true);

            try
            {
                LicenseState local = manager.EvaluateLocal();

                if (!local.CanOperate)
                    throw new InvalidOperationException(local.Message);

                if (local.IsTrial)
                {
                    LicenseStorage.PendingTrialPurchase? pending = manager.GetPendingTrialPurchase();
                    int planId;
                    int quantity;
                    string renewal;
                    string requestToken;

                    if (pending != null)
                    {
                        planId = pending.PlanId;
                        quantity = pending.Quantity;
                        renewal = pending.Renewal;
                        requestToken = pending.RequestToken;
                    }
                    else
                    {
                        if (!TryGetAdditionalPurchase(out PaddlePlan? plan, out quantity, out renewal, out _))
                            throw new InvalidOperationException("Odaberite trajanje licence, broj licenci i način obnove.");

                        planId = plan!.Id;
                        requestToken = LicenseApiClient.NewRequestToken();
                    }

                    CheckoutResponse checkout = await manager.StartTrialPurchaseAsync(planId, quantity, renewal, requestToken);

                    if (!IsLoaded || !ReferenceEquals(manager, _licensingManager)) return;

                    _pendingTrialPurchase = manager.GetPendingTrialPurchase();

                    LicenseApiClient.WpfLicenseResult result = await manager.GetWpfLicenseAsync(checkout.TransactionId, requestToken);

                    if (!IsLoaded || !ReferenceEquals(manager, _licensingManager)) return;

                    if (result.Status == "ready")
                    {
                        await ActivatePurchasedTrialLicenseAsync(manager, checkout.TransactionId, requestToken, result.LicenseKey);
                        ResetLicensingCheckout();
                        SetLicensingBusy(false);
                        await LoadLicensingAsync();

                        if (IsLoaded)
                            LicenciranjePorukaText.Text = "Vaša licenca je uspješno aktivirana. Svi vaši podaci su sačuvani.";

                        return;
                    }

                    if (result.Status != "processing")
                        throw new InvalidOperationException("Trenutno nije moguće potvrditi kupovinu.");

                    await OpenLicensingCheckoutAsync(checkout, "new_purchase");
                }
                else
                {
                    if (!TryGetAdditionalPurchase(out PaddlePlan? plan, out int quantity, out string renewal, out _))
                        throw new InvalidOperationException("Odaberite trajanje licence, broj licenci i način obnove.");

                    CheckoutResponse checkout = await manager.StartAdditionalLicensesAsync(
                        plan!.Id, quantity, renewal, LicenseApiClient.NewRequestToken());

                    if (IsLoaded && ReferenceEquals(manager, _licensingManager))
                        await OpenLicensingCheckoutAsync(checkout, "additional_licenses");
                }
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[LICENSING] Kupovina.", ex);

                if (IsLoaded && ReferenceEquals(manager, _licensingManager))
                {
                    SetLicensingBusy(false);

                    if (_isTrialLicense)
                        await LoadLicensingAsync();

                    ShowLicensingError("Kupovina nije završena.\n\n" + ex.Message);
                }
            }
            finally
            {
                SetLicensingBusy(false);
            }
        }

        private void DodatneLicenceIzbor_Changed(object sender, SelectionChangedEventArgs e) =>
            UpdateAdditionalPrice();

        private void DodatneLicenceKolicina_Changed(object sender, TextChangedEventArgs e) =>
            UpdateAdditionalPrice();

        private bool TryGetAdditionalPurchase(out PaddlePlan? plan, out int quantity, out string renewal, out long unitAmount)
        {
            plan = DodatneLicencePlanCombo?.SelectedItem as PaddlePlan;
            quantity = 0;
            unitAmount = 0;
            renewal = (DodatneLicenceObnovaCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;

            if (plan == null || !int.TryParse(DodatneLicenceKolicinaText?.Text, out quantity)
                || quantity is < 1 or > 10 || renewal is not ("subscription" or "one_time")) return false;

            int selectedQuantity = quantity;
            PaddlePriceTier? tier = plan.Tiers.FirstOrDefault(x =>
                selectedQuantity >= x.Min && (x.Max == null || selectedQuantity <= x.Max));

            if (tier == null || tier.Amount <= 0) return false;

            string? price = renewal == "subscription" ? tier.RecurringPriceId : tier.OneTimePriceId;
            if (string.IsNullOrWhiteSpace(price)) return false;

            unitAmount = tier.Amount;
            return true;
        }

        private void UpdateAdditionalPrice()
        {
            if (DodatneLicenceCijenaText == null || KupiDodatneLicenceButton == null) return;

            if (_isTrialLicense && _pendingTrialPurchase != null)
            {
                DodatneLicenceCijenaText.Text = "Nezavršena kupovina";
                KupiDodatneLicenceButton.Content = "Nastavi kupovinu";
                KupiDodatneLicenceButton.IsEnabled = !_licensingBusy && _licensingManager != null
                    && _licensingCustomer != null && _licensingTransactionId == null;
                return;
            }

            KupiDodatneLicenceButton.Content = "Nastavi na plaćanje";

            if (!TryGetAdditionalPurchase(out _, out int quantity, out _, out long unitAmount))
            {
                DodatneLicenceCijenaText.Text = "Odaberite trajanje i broj licenci.";
                KupiDodatneLicenceButton.IsEnabled = false;
                return;
            }

            var culture = CultureInfo.GetCultureInfo("de-DE");

            DodatneLicenceCijenaText.Text = $"{(unitAmount / 100m).ToString("N2", culture)} EUR × {quantity} = "
                + $"{(unitAmount * quantity / 100m).ToString("N2", culture)} EUR";

            KupiDodatneLicenceButton.IsEnabled = !_licensingBusy && _licensingManager != null
                && _licensingCustomer != null && _licensingTransactionId == null;
        }

        private async Task OpenLicensingCheckoutAsync(CheckoutResponse checkout, string operation)
        {
            if (_licensingCustomer == null || _licensingTransactionId != null)
                throw new InvalidOperationException("Plaćanje trenutno nije dostupno. Pokušajte kasnije.");

            _licensingCheckoutInitializing = true;
            _licensingTransactionId = checkout.TransactionId;
            _licensingOperation = operation;
            _licensingPaymentCompleted = false;

            LicenciranjeCheckoutPanel.Visibility = Visibility.Visible;
            LicenciranjeCheckoutStatusText.Text = "Otvaranje plaćanja...";
            LicenciranjePaddleWebView.Height = 700;

            UpdateLicensingButtons();

            try
            {
                await LicenciranjePaddleWebView.EnsureCoreWebView2Async();

                if (!IsLoaded || _licensingTransactionId != checkout.TransactionId) return;

                LicenciranjePaddleWebView.CoreWebView2.WebMessageReceived -= LicensingPaddle_WebMessageReceived;
                LicenciranjePaddleWebView.CoreWebView2.WebMessageReceived += LicensingPaddle_WebMessageReceived;

                string theme = App.CurrentTheme == "Svijetla" ? "light" : "dark";

                LicenciranjePaddleWebView.CoreWebView2.Navigate(
                    "https://caupo.app/checkout/wpf.php?_ptxn=" + Uri.EscapeDataString(checkout.TransactionId) + "#" + theme);
            }
            catch
            {
                ResetLicensingCheckout();
                throw;
            }
            finally
            {
                _licensingCheckoutInitializing = false;
            }
        }

        private void LicensingPaddle_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string? transactionId = _licensingTransactionId;
            if (transactionId == null) return;

            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out Uri? source)
                || source.Scheme != Uri.UriSchemeHttps
                || !string.Equals(source.Host, "caupo.app", StringComparison.OrdinalIgnoreCase)
                || source.AbsolutePath != "/checkout/wpf.php"
                || source.Query != "?_ptxn=" + transactionId) return;

            try
            {
                using JsonDocument document = JsonDocument.Parse(e.WebMessageAsJson);
                JsonElement root = document.RootElement;

                if (!root.TryGetProperty("type", out JsonElement type)
                    || !root.TryGetProperty("transaction_id", out JsonElement transaction)
                    || transaction.GetString() != transactionId) return;

                switch (type.GetString())
                {
                    case "caupo-checkout-ready":
                        SendLicensingCustomer();
                        break;

                    case "caupo-checkout-opened":
                        LicenciranjeCheckoutStatusText.Text = string.Empty;
                        break;

                    case "caupo-checkout-resize":
                        if (root.TryGetProperty("height", out JsonElement height)
                            && height.TryGetDouble(out double pixels) && double.IsFinite(pixels)
                            && pixels >= 200 && pixels <= 5000)
                            LicenciranjePaddleWebView.Height = Math.Ceiling(pixels);
                        break;

                    case "caupo-checkout-completed":
                        if (_licensingPaymentCompleted) break;

                        _licensingPaymentCompleted = true;
                        LicenciranjeCheckoutStatusText.Text = "Plaćanje je prihvaćeno. Čekamo potvrdu kupovine...";

                        _licensingPollCts?.Cancel();
                        _licensingPollCts?.Dispose();
                        _licensingPollCts = new CancellationTokenSource();

                        _ = ConfirmLicensingPurchaseAsync(transactionId, _licensingOperation!, _licensingPollCts.Token);
                        break;

                    case "caupo-checkout-closed":
                        if (!_licensingPaymentCompleted)
                            LicenciranjeCheckoutStatusText.Text = "Prozor za plaćanje je zatvoren.";
                        break;

                    case "caupo-checkout-error":
                        LicenciranjeCheckoutStatusText.Text = root.TryGetProperty("message", out JsonElement message)
                            ? message.GetString() ?? "Došlo je do problema pri plaćanju." : "Došlo je do problema pri plaćanju.";
                        break;
                }
            }
            catch (JsonException ex)
            {
                AuditLogService.WriteTechnical("[LICENSING] WebView poruka.", ex);
            }
        }

        private async Task ActivatePurchasedTrialLicenseAsync(LicenseManager manager,
            string transactionId, string requestToken, string licenseKey)
        {
            _trialActivationRunning = true;
            ZatvoriLicenciranjeCheckoutButton.IsEnabled = false;

            try
            {
                LicenseState state = await manager.ActivateAsync(licenseKey);

                if (!state.CanOperate || state.IsTrial)
                    throw new InvalidOperationException(state.Message);

                manager.ClearCompletedTrialPurchase(transactionId, requestToken);
                _pendingTrialPurchase = null;
                _isTrialLicense = false;
            }
            finally
            {
                _trialActivationRunning = false;
                ZatvoriLicenciranjeCheckoutButton.IsEnabled = true;
            }
        }

        private async Task ConfirmTrialPurchaseAsync(LicenseManager manager, string transactionId, CancellationToken cancellationToken)
        {
            LicenseStorage.PendingTrialPurchase pending = manager.GetPendingTrialPurchase()
                ?? throw new InvalidOperationException("Nije moguće pronaći započetu kupovinu.");

            if (pending.TransactionId != transactionId)
                throw new InvalidOperationException("Ova kupovina ne pripada vašoj licenci. Kontaktirajte Caupo podršku.");

            for (int attempt = 0; attempt < 60; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                LicenseApiClient.WpfLicenseResult result;

                try
                {
                    result = await manager.GetWpfLicenseAsync(transactionId, pending.RequestToken, cancellationToken);
                }
                catch (HttpRequestException ex)
                {
                    AuditLogService.WriteTechnical("[LICENSING] Provjera servera.", ex);
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                    continue;
                }

                if (cancellationToken.IsCancellationRequested || _licensingTransactionId != transactionId
                    || !IsLoaded || !ReferenceEquals(manager, _licensingManager)) return;

                if (result.Status == "ready")
                {
                    LicenciranjeCheckoutStatusText.Text = "Aktiviranje licence...";

                    await ActivatePurchasedTrialLicenseAsync(manager, transactionId, pending.RequestToken, result.LicenseKey);

                    if (!IsLoaded || !ReferenceEquals(manager, _licensingManager)) return;

                    ResetLicensingCheckout();
                    await LoadLicensingAsync();

                    LicenciranjePorukaText.Text = pending.Quantity == 1
                        ? "Vaša licenca je uspješno aktivirana. Svi vaši podaci su sačuvani."
                        : $"Vaša licenca je aktivirana. Preostale licence ({pending.Quantity - 1}) možete aktivirati na drugim računarima.";

                    return;
                }

                if (result.Status != "processing")
                    throw new InvalidOperationException("Trenutno nije moguće potvrditi kupovinu.");

                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }

            if (IsLoaded && _licensingTransactionId == transactionId)
                LicenciranjeCheckoutStatusText.Text = "Vaše licence još nisu spremne. "
                    + "Možete zatvoriti ovaj prozor i kasnije nastaviti kupovinu. Nemojte ponovo plaćati istu narudžbu.";
        }

        private async Task ConfirmLicensingPurchaseAsync(string transactionId, string operation, CancellationToken cancellationToken)
        {
            try
            {
                LicenseManager? manager = _licensingManager;
                if (manager == null) return;

                if (operation == "new_purchase")
                {
                    await ConfirmTrialPurchaseAsync(manager, transactionId, cancellationToken);
                    return;
                }

                for (int attempt = 0; attempt < 60; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        CustomerLicensesResponse response = await manager.GetCustomerLicensesAsync(transactionId, cancellationToken);

                        if (cancellationToken.IsCancellationRequested || _licensingTransactionId != transactionId || !IsLoaded) return;

                        CustomerOrderStatus? order = response.Order;

                        if (order?.Confirmed == true && order.OrderType == operation)
                        {
                            int issued = order.IssuedCount;
                            ResetLicensingCheckout();

                            if (operation is "license_renewal" or "subscription_renewal")
                                await manager.RefreshAsync();

                            await LoadLicensingAsync();

                            if (IsLoaded)
                                LicenciranjePorukaText.Text = operation switch
                                {
                                    "additional_licenses" => $"Uspješno ste kupili {issued} dodatnih licenci.",
                                    "subscription_renewal" => "Vaša licenca je obnovljena. Automatska obnova je uključena.",
                                    _ => "Vaša licenca je uspješno obnovljena."
                                };

                            return;
                        }

                        if (order?.Status == "failed")
                        {
                            LicenciranjeCheckoutStatusText.Text = "Kupovinu trenutno nije moguće završiti. Provjerite uplatu prije ponovnog plaćanja.";
                            return;
                        }
                    }
                    catch (HttpRequestException ex)
                    {
                        AuditLogService.WriteTechnical("[LICENSING] Provjera servera.", ex);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                }

                if (IsLoaded && _licensingTransactionId == transactionId)
                    LicenciranjeCheckoutStatusText.Text = "Čekamo konačnu potvrdu kupovine. Vaše licence još nisu spremne. "
                        + "Možete zatvoriti ovaj prozor i kasnije osvježiti prikaz licenci.";
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[LICENSING] Potvrda kupovine.", ex);

                if (IsLoaded && _licensingTransactionId == transactionId)
                    LicenciranjeCheckoutStatusText.Text = "Trenutno nije moguće provjeriti kupovinu. Pokušajte kasnije.";
            }
        }

        private void SendLicensingCustomer()
        {
            if (_licensingTransactionId == null || _licensingCustomer == null
                || LicenciranjePaddleWebView.CoreWebView2 == null) return;

            PaddleCustomer c = _licensingCustomer;

            string request = JsonSerializer.Serialize(new
            {
                type = "caupo-start-checkout",
                transaction_id = _licensingTransactionId,
                customer = new
                {
                    company_name = c.CompanyName,
                    contact_name = c.ContactName,
                    email = c.Email,
                    phone = c.Phone,
                    address = c.Address,
                    city = c.City,
                    postal_code = c.PostalCode,
                    country_code = c.CountryCode,
                    tax_number = c.TaxNumber
                }
            });

            LicenciranjePaddleWebView.CoreWebView2.PostWebMessageAsJson(request);
        }

        private async void ZatvoriLicenciranjeCheckout_Click(object sender, RoutedEventArgs e)
        {
            if (_licensingCheckoutInitializing || _trialActivationRunning) return;

            bool completed = _licensingPaymentCompleted;
            bool trialPurchase = _licensingOperation == "new_purchase";

            ResetLicensingCheckout();

            if (completed || trialPurchase) await LoadLicensingAsync();
        }

        private void ResetLicensingCheckout()
        {
            _licensingPollCts?.Cancel();
            _licensingPollCts?.Dispose();
            _licensingPollCts = null;
            _licensingTransactionId = null;
            _licensingOperation = null;
            _licensingPaymentCompleted = false;

            LicenciranjeCheckoutPanel.Visibility = Visibility.Collapsed;

            if (LicenciranjePaddleWebView.CoreWebView2 != null)
                LicenciranjePaddleWebView.CoreWebView2.Navigate("about:blank");

            UpdateLicensingButtons();
        }

        private void SetLicensingBusy(bool busy)
        {
            _licensingBusy = busy;
            UpdateLicensingButtons();
        }

        private void UpdateLicensingButtons()
        {
            if (ObnoviLicencuButton == null || KupiDodatneLicenceButton == null
                || OtvoriUpravljanjePlacanjimaButton == null) return;

            bool available = !_licensingBusy && !_trialActivationRunning && _licensingTransactionId == null;

            ObnoviLicencuButton.IsEnabled = available && !_isTrialLicense
                && (_localCustomerLicense?.CanRenew == true || _localCustomerLicense?.CanResubscribe == true);

            CustomerLicenseSubscription? subscription = _localCustomerLicense?.Subscription;

            OtkaziAutomatskuObnovuButton.IsEnabled = available && !_isTrialLicense
                && subscription != null && !subscription.CancelAtPeriodEnd
                && subscription.Status is "active" or "past_due";

            OtvoriUpravljanjePlacanjimaButton.IsEnabled = available && !_isTrialLicense
                && _licensingManager != null && _licensingCustomer != null && _localCustomerLicense != null;

            bool selectionAvailable = available && _pendingTrialPurchase == null;

            DodatneLicencePlanCombo.IsEnabled = selectionAvailable;
            DodatneLicenceKolicinaText.IsEnabled = selectionAvailable;
            DodatneLicenceObnovaCombo.IsEnabled = selectionAvailable;

            UpdateAdditionalPrice();
        }

        private static string FormatLicenseDate(DateTimeOffset? date) =>
            date?.ToLocalTime().ToString("dd.MM.yyyy. HH:mm", CultureInfo.CurrentCulture) ?? "—";

        private static string FormatServerDate(string? date) =>
            DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTime value)
                ? value.ToLocalTime().ToString("dd.MM.yyyy. HH:mm", CultureInfo.CurrentCulture) : "—";

        private void ShowLicensingError(string message)
        {
            LicenciranjePorukaText.Text = message;
            ShowSettingsMessage("Caupo - Licenciranje", message);
        }

        private void ShowSettingsMessage(string title, string message)
        {
            var dialog = new MyMessageBox();
            Window? owner = Window.GetWindow(this);

            if (owner != null)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }

            dialog.MessageTitle.Text = title;
            dialog.MessageText.Text = message;
            dialog.ShowDialog();
        }

        private void DisposeLicensing()
        {
            _licensingPollCts?.Cancel();
            _licensingPollCts?.Dispose();
            _licensingPollCts = null;
            _licensingTransactionId = null;

            if (LicenciranjePaddleWebView.CoreWebView2 != null)
                LicenciranjePaddleWebView.CoreWebView2.WebMessageReceived -= LicensingPaddle_WebMessageReceived;

            LicenciranjePaddleWebView.Dispose();
            _licensingManager?.Dispose();
            _licensingManager = null;
        }

        #endregion
    }
}