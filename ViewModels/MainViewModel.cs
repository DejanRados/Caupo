using Caupo.Services;
using Caupo.Data;
using Caupo.Helpers;
using Caupo.Licensing;
using Caupo.Licensing.Models;
using Caupo.Properties;
using Caupo.Server;
using Caupo.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Configuration;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LicenseManager = Caupo.Licensing.LicenseManager;

namespace Caupo.ViewModels;

public class MainViewModel : INotifyPropertyChanged
{
    private object? _currentPage;
    private DispatcherTimer? _licenseTimer;
    private bool _licenseCheckRunning;
    private LicenseOperationalStatus _lastLicenseStatus = LicenseOperationalStatus.NotActivated;

    private readonly HttpApiServer _httpServer = new(5001);

    public object? CurrentPage
    {
        get => _currentPage;
        set
        {
            if (ReferenceEquals(_currentPage, value)) return;
            if (_currentPage is LicenseWizardPage && _licenseTimer is null && value is not LicenseWizardPage) return;

            _currentPage = value;
            OnPropertyChanged();
        }
    }

    public MainViewModel()
    {
        Debug.WriteLine("[MAIN] MainViewModel kreiran.");
        Debug.WriteLine("[SETTINGS] user.config = " +
            ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath);

        Application.Current.Dispatcher.BeginInvoke(new Action(async () =>
        {
            await StartApplicationAsync();
        }));
    }

    private async Task StartApplicationAsync()
    {
        try
        {
            Debug.WriteLine("[MAIN] Pokrećem inicijalizaciju aplikacije.");

            if (!await CheckDatabaseAsync())
            {
                AuditLogService.WriteTechnical("[MAIN] Startup prekinut jer baza nije dostupna ili nije prošla provjeru integriteta.");
                return;
            }

            Debug.WriteLine("[LICENSE] Provjera Caupo Licensing 2.0 licence.");

            LicenseState state;
            string? warning = null;

            using (var manager = new LicenseManager())
            {
                state = await manager.InitializeAsync();

                if (state.CanOperate && state.RequiresWarning)
                    warning = await GetLicenseWarningAsync(manager, state);
            }

            Debug.WriteLine($"[LICENSE] Status={state.Status}, Message={state.Message}");

            if (state.CanOperate)
            {
                if (warning != null)
                    ShowLicenseMessage(warning);

                state = CheckLocalLicense();

                if (!state.CanOperate)
                {
                    OpenLicenseWizard(state);
                    return;
                }

                _lastLicenseStatus = state.Status;
                StartLicenseTimer(state);
                await HandleValidLicenseAsync();
                return;
            }

            OpenLicenseWizard(state);
        }
        catch (Exception ex)
        {
            StopLicenseTimer();
            AuditLogService.WriteTechnical("[MAIN] Neočekivana greška u startupu.", ex);

            ShowLicenseMessage("Caupo nije moguće pokrenuti.\n\n"
                + "Zatvorite aplikaciju i pokušajte ponovo.\n\n"
                + "Ako se problem ponovi, kontaktirajte Caupo podršku.");
        }
    }

    private void StartLicenseTimer(LicenseState state)
    {
        if (_licenseTimer is not null)
            return;

        _licenseTimer = new DispatcherTimer
        {
            Interval = GetLicenseCheckInterval(state)
        };

        _licenseTimer.Tick += LicenseTimer_Tick;
        SystemEvents.TimeChanged += SystemEvents_TimeChanged;
        Application.Current.Exit += Application_Exit;

        _licenseTimer.Start();

        Debug.WriteLine("[LICENSE] Periodična provjera licence pokrenuta.");
    }

    private static TimeSpan GetLicenseCheckInterval(LicenseState state)
    {
        TimeSpan interval = TimeSpan.FromHours(1);

        DateTimeOffset? boundary = state.Status switch
        {
            LicenseOperationalStatus.Active => state.PaidUntil,
            LicenseOperationalStatus.GracePeriod => state.GraceUntil,
            _ => null
        };

        if (!boundary.HasValue)
            return interval;

        TimeSpan remaining = boundary.Value - DateTimeOffset.UtcNow;

        if (remaining <= TimeSpan.FromSeconds(1))
            return TimeSpan.FromSeconds(1);

        return remaining < interval ? remaining : interval;
    }

    private void StopLicenseTimer()
    {
        if (_licenseTimer is null)
            return;

        SystemEvents.TimeChanged -= SystemEvents_TimeChanged;
        Application.Current.Exit -= Application_Exit;

        _licenseTimer.Stop();
        _licenseTimer.Tick -= LicenseTimer_Tick;
        _licenseTimer = null;

        Debug.WriteLine("[LICENSE] Periodična provjera licence zaustavljena.");

        StopHttpServer();
    }

    // =====================================================
    // HTTP SERVER
    // =====================================================

    private void StartHttpServer()
    {
        if (!CashRegisterConfigurationService.IsMainCashRegister)
            return;

        try
        {
            Task.Run(_httpServer.StartAsync).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            AuditLogService.WriteTechnical("[HTTP SERVER] Greška pri pokretanju servera.", ex);
        }
    }

    private void StopHttpServer()
    {
        try
        {
            Task.Run(_httpServer.StopAsync).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            AuditLogService.WriteTechnical("[HTTP SERVER] Greška pri zaustavljanju servera.", ex);
        }
    }

    private void Application_Exit(object sender, ExitEventArgs e)
    {
        StopLicenseTimer();
    }

    private static LicenseState CheckLocalLicense()
    {
        try
        {
            using var manager = new LicenseManager();
            return manager.EvaluateLocal();
        }
        catch (Exception ex)
        {
            AuditLogService.WriteTechnical("[LICENSE] Greška lokalne provjere.", ex);

            return new LicenseState(LicenseOperationalStatus.Invalid,
                "Nije moguće provjeriti vašu licencu. Ponovo pokrenite Caupo. Ako se problem ponovi, kontaktirajte Caupo podršku.");
        }
    }

    private void SystemEvents_TimeChanged(object? sender, EventArgs e)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;

        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
        {
            if (_licenseTimer is null)
                return;

            AuditLogService.WriteTechnical("[LICENSE] Promijenjeno Windows sistemsko vrijeme.");

            LicenseState state = CheckLocalLicense();

            Debug.WriteLine($"[LICENSE] Provjera nakon promjene vremena: {state.Status}");

            if (!state.CanOperate)
            {
                StopLicenseTimer();
                OpenLicenseWizard(state);
                return;
            }

            _licenseTimer.Interval = state.RequiresWarning && _lastLicenseStatus != LicenseOperationalStatus.GracePeriod
                ? TimeSpan.FromSeconds(1)
                : GetLicenseCheckInterval(state);
        }));
    }

    private async void LicenseTimer_Tick(object? sender, EventArgs e)
    {
        DispatcherTimer? timer = _licenseTimer;

        if (_licenseCheckRunning || timer is null || !ReferenceEquals(sender, timer))
            return;

        _licenseCheckRunning = true;

        try
        {
            LicenseState state;
            string? warning = null;

            using (var manager = new LicenseManager())
            {
                state = await manager.RefreshAsync();

                if (!ReferenceEquals(_licenseTimer, timer))
                    return;

                if (state.CanOperate && state.RequiresWarning
                    && _lastLicenseStatus != LicenseOperationalStatus.GracePeriod)
                    warning = await GetLicenseWarningAsync(manager, state);
            }

            if (!ReferenceEquals(_licenseTimer, timer))
                return;

            if (state.CanOperate)
                state = CheckLocalLicense();

            Debug.WriteLine($"[LICENSE] Periodična provjera: {state.Status}, PaidUntil={state.PaidUntil:O}");

            if (state.CanOperate)
            {
                if (warning != null && state.RequiresWarning)
                    ShowLicenseMessage(warning);

                if (!ReferenceEquals(_licenseTimer, timer))
                    return;

                state = CheckLocalLicense();

                if (state.CanOperate)
                {
                    _lastLicenseStatus = state.Status;
                    timer.Interval = GetLicenseCheckInterval(state);
                    return;
                }
            }

            StopLicenseTimer();
            OpenLicenseWizard(state);
        }
        catch (Exception ex)
        {
            AuditLogService.WriteTechnical("[LICENSE] Greška periodične provjere.", ex);

            if (!ReferenceEquals(_licenseTimer, timer))
                return;

            LicenseState state = CheckLocalLicense();

            if (!state.CanOperate)
            {
                StopLicenseTimer();
                OpenLicenseWizard(state);
                return;
            }

            timer.Interval = GetLicenseCheckInterval(state);
        }
        finally
        {
            _licenseCheckRunning = false;
        }
    }

    private static async Task<string> GetLicenseWarningAsync(LicenseManager manager, LicenseState state)
    {
        if (state.IsTrial)
        {
            if (!state.GraceUntil.HasValue)
                return state.Message;

            DateTimeOffset expires = state.GraceUntil.Value.ToLocalTime();
            TimeSpan remaining = expires - DateTimeOffset.Now;

            string remainingText = remaining.TotalDays >= 1
                ? $"{(int)remaining.TotalDays} dana i {remaining.Hours} sati"
                : remaining.TotalHours >= 1
                    ? $"{(int)remaining.TotalHours} sati i {remaining.Minutes} minuta"
                    : $"{Math.Max(0, (int)Math.Ceiling(remaining.TotalMinutes))} minuta";

            return "Vaš probni period uskoro ističe.\n\n"
                + $"Preostalo vrijeme: {remainingText}.\n\n"
                + $"Datum isteka: {expires:dd.MM.yyyy. HH:mm}.\n\n"
                + "Za nastavak rada kupite licencu u Postavke → Licenciranje.\n\n"
                + "Svi vaši poslovni podaci i postavke ostat će sačuvani.";
        }

        string deadline = state.GraceUntil.HasValue
            ? $"\n\nMožete nastaviti raditi do {state.GraceUntil.Value.ToLocalTime():dd.MM.yyyy. HH:mm}."
            : string.Empty;

        string fallback = "Vaša licenca je istekla." + deadline
            + "\n\nMolimo vas da obnovite licencu na vrijeme kako biste izbjegli prekid rada.";

        if (state.Status != LicenseOperationalStatus.GracePeriod)
            return fallback;

        try
        {
            CustomerLicensesResponse response = await manager.GetCustomerLicensesAsync();

            CustomerLicense? license = response.Licenses.FirstOrDefault(x =>
                string.Equals(x.LicensePublicId, state.LicenseId, StringComparison.OrdinalIgnoreCase));

            if (license?.Subscription?.Status == "past_due")
            {
                return "Automatska obnova vaše licence nije uspjela.\n\n"
                    + "Provjerite imate li dovoljno sredstava na kartici ili promijenite karticu u:\n\n"
                    + "Postavke → Licenciranje → Upravljanje plaćanjima."
                    + deadline;
            }
        }
        catch (Exception ex)
        {
            AuditLogService.WriteTechnical("[LICENSE] Provjera statusa pretplate.", ex);
        }

        return fallback;
    }

    // =====================================================
    // PROVJERA BAZE PODATAKA
    // =====================================================

    private static async Task<bool> CheckDatabaseAsync()
    {
        const string message = "Nije moguće pristupiti poslovnim podacima.\n\n"
            + "Ako koristite dodatnu kasu, provjerite je li glavna kasa uključena i dostupna na mreži.\n\n"
            + "Ako se problem ponovi, kontaktirajte Caupo podršku.";

        try
        {
            Debug.WriteLine("[DB] Provjera veze sa bazom.");

            await using var context = new AppDbContext();

            if (!await context.Database.CanConnectAsync())
            {
                AuditLogService.WriteTechnical("[DB] Baza podataka nije dostupna.");
                ShowLicenseMessage(message);
                return false;
            }

            Debug.WriteLine("[DB] Veza sa bazom je uspješna.");
            Debug.WriteLine("[DB] Pokrenuta provjera integriteta baze.");

            await context.Database.OpenConnectionAsync();

            string? result;

            await using (var command = context.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = "PRAGMA quick_check;";
                result = (await command.ExecuteScalarAsync())?.ToString();
            }

            await context.Database.CloseConnectionAsync();

            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                AuditLogService.WriteTechnical($"[DB] Provjera integriteta nije uspjela: {result ?? "Nema rezultata provjere."}");

                ShowLicenseMessage("Baza podataka nije prošla provjeru integriteta.\n\n"
                    + "Kontaktirajte Caupo tehničku podršku.");

                return false;
            }

            Debug.WriteLine("[DB] Provjera integriteta baze uspješno završena.");
            return true;
        }
        catch (Exception ex)
        {
            AuditLogService.WriteTechnical("[DB] Greška pri povezivanju ili provjeri integriteta.", ex);
            ShowLicenseMessage(message);
            return false;
        }
    }

    public void SetColors()
    {
        string tema = Settings.Default.Tema ?? string.Empty;
        bool darkTheme = string.Equals(tema, "Tamna", StringComparison.OrdinalIgnoreCase);

        Color fontColor = darkTheme
            ? Color.FromRgb(244, 244, 244)
            : Color.FromRgb(45, 45, 48);

        Color backgroundColor = darkTheme
            ? Color.FromRgb(45, 45, 48)
            : Color.FromRgb(244, 244, 244);

        Application.Current.Resources["GlobalFontColor"] = new SolidColorBrush(fontColor);
        Application.Current.Resources["GlobalBackgroundColor"] = new SolidColorBrush(backgroundColor);

        Debug.WriteLine($"[THEME] Tema: {tema}");
        Debug.WriteLine($"[THEME] GlobalFontColor = {fontColor}");
        Debug.WriteLine($"[THEME] GlobalBackgroundColor = {backgroundColor}");
    }

    private async Task HandleValidLicenseAsync()
    {
        Globals.ulogovaniKorisnik = null;

        if (!CompanySettingsComplete())
        {
            Debug.WriteLine("[MAIN] Podaci firme nisu kompletni. Otvaram SettingsPage.");

            var page = new SettingsPage();
            var vm = (SettingsViewModel)page.DataContext;

            vm.InitialSetupCompleted = async () =>
            {
                if (!ReferenceEquals(CurrentPage, page) || _licenseTimer is null)
                    return;

                LicenseState state = CheckLocalLicense();

                if (!state.CanOperate)
                {
                    StopLicenseTimer();
                    OpenLicenseWizard(state);
                    return;
                }

                await HandleValidLicenseAsync();
            };

            PageNavigator.NavigateWithFade(page);
            return;
        }

        DispatcherTimer? timer = _licenseTimer;

        try
        {
            bool azurirano = await TaxRatesJsonService.SynchronizeAsync(Settings.Default.Country);

            if (!ReferenceEquals(_licenseTimer, timer) || timer == null)
                return;

            if (azurirano)
            {
                Debug.WriteLine("[PORESKE STOPE] Poreske stope su ažurirane.");

                ShowLicenseMessage(
                    "Poreske stope su uspješno ažurirane.\n\n" +
                    "Provjerite da li je potrebno korigovati poreske stope dodijeljene artiklima.");
            }
        }
        catch (Exception ex)
        {
            AuditLogService.WriteTechnical("[PORESKE STOPE] Greška pri ažuriranju poreskih stopa.", ex);

            StopLicenseTimer();

            ShowLicenseMessage(
                "Ažuriranje poreskih stopa nije uspjelo.\n\n" +
                ex.Message + "\n\n" +
                "Ponovo pokrenite Caupo.");

            return;
        }

        if (!ReferenceEquals(_licenseTimer, timer))
            return;

        StartHttpServer();

        Debug.WriteLine("[MAIN] Otvaram LoginPage.");
        CurrentPage = new LoginPage();
    }

    private static bool CompanySettingsComplete()
    {
        var settings = Settings.Default;

        if (string.IsNullOrWhiteSpace(settings.Firma) ||
            string.IsNullOrWhiteSpace(settings.Adresa) ||
            string.IsNullOrWhiteSpace(settings.Mjesto) ||
            string.IsNullOrWhiteSpace(settings.JIB) ||
            string.IsNullOrWhiteSpace(settings.Email))
            return false;

        if (settings.PDVKorisnik is not ("DA" or "NE"))
            return false;

        if (settings.PDVKorisnik == "DA" &&
            !string.Equals(settings.Country, nameof(SettingsViewModel.Drzava.Hrvatska), StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(settings.PDV))
            return false;

        return true;
    }

    private void OpenLicenseWizard(LicenseState state)
    {
        Debug.WriteLine($"[LICENSE] Otvaram LicenseWizardPage. Status={state.Status}");

        if (CurrentPage is LicenseWizardPage previousPage)
            previousPage.ActivationSucceeded -= LicenseWizard_ActivationSucceeded;

        var page = new LicenseWizardPage();
        page.ActivationSucceeded += LicenseWizard_ActivationSucceeded;
        CurrentPage = page;

        if (state.Status is LicenseOperationalStatus.Invalid or LicenseOperationalStatus.ClockError)
        {
            ShowLicenseMessage(state.Message);
        }
        else if (state.Status == LicenseOperationalStatus.Expired)
        {
            string message = state.IsTrial
                ? "Vaš probni period je istekao.\n\nZa nastavak rada kupite ili aktivirajte licencu."
                : "Vaša licenca je istekla.\n\nZa nastavak rada potrebno je obnoviti licencu.";

            ShowLicenseMessage(message + "\n\nSvi vaši poslovni podaci i postavke su sačuvani.");
        }
    }

    private async void LicenseWizard_ActivationSucceeded(object? sender, EventArgs e)
    {
        if (sender is not LicenseWizardPage page || !ReferenceEquals(CurrentPage, page))
            return;

        page.ActivationSucceeded -= LicenseWizard_ActivationSucceeded;

        Debug.WriteLine("[LICENSE] Aktivacija potvrđena. Nastavljam startup.");

        LicenseState state = CheckLocalLicense();

        if (!state.CanOperate)
        {
            OpenLicenseWizard(state);
            return;
        }

        _lastLicenseStatus = state.Status;
        StartLicenseTimer(state);
        await HandleValidLicenseAsync();
    }

    private static void ShowLicenseMessage(string message)
    {
        var dialog = new MyMessageBox();
        Window? owner = Application.Current.MainWindow;

        if (owner is not null && owner.IsLoaded)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dialog.MessageTitle.Text = "Caupo";
        dialog.MessageText.Text = message;
        dialog.ShowDialog();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}