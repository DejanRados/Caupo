using Caupo.Properties;
using Caupo.Views;
using CommunityToolkit.Mvvm.Input;
using System.Windows;
using System.Windows.Input;
using static Caupo.Data.DatabaseTables;
using static Caupo.Helpers.TaxIdValidation;

namespace Caupo.ViewModels
{
    public class BuyerPopupViewModel
    {
        public TblKupci Model { get; }

        public bool IsSerbia => Settings.Default.Country == "Srbija";
        public bool ShowPdvNumber => !IsSerbia;

        public string TaxIdLabel => Settings.Default.Country switch
        {
            "Srbija" => "PIB",
            "Hrvatska" => "OIB",
            _ => "JIB"
        };

        public string PdvLabel => Settings.Default.Country == "Hrvatska"
            ? "PDV ID (opcionalno)"
            : "PDV broj (opcionalno)";

        public ICommand SaveCommand { get; }
        public ICommand CancelCommand { get; }

        public event EventHandler<bool>? CloseRequested;

        public BuyerPopupViewModel(TblKupci? kupac = null)
        {
            Model = kupac == null ? new TblKupci() : new TblKupci
            {
                IdKupca = kupac.IdKupca,
                Kupac = kupac.Kupac,
                Adresa = kupac.Adresa,
                Mjesto = kupac.Mjesto,
                JIB = kupac.JIB,
                PDV = kupac.PDV,
                JBKJS = kupac.JBKJS
            };

            SaveCommand = new RelayCommand(Save);
            CancelCommand = new RelayCommand(Cancel);
        }

        public static bool IsCitizen(string? name)
        {
            return string.Equals(name?.Trim(), "Gradjani", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name?.Trim(), "Građani", StringComparison.OrdinalIgnoreCase);
        }

        public static string? Validate(TblKupci kupac)
        {
            string naziv = kupac.Kupac?.Trim() ?? string.Empty;
            string adresa = kupac.Adresa?.Trim() ?? string.Empty;
            string mjesto = kupac.Mjesto?.Trim() ?? string.Empty;
            string jib = kupac.JIB?.Trim() ?? string.Empty;
            string pdv = kupac.PDV?.Trim().ToUpperInvariant() ?? string.Empty;
            string jbkjs = kupac.JBKJS?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(naziv))
                return "Unesite naziv kupca.";

            if (IsCitizen(naziv))
                return "Naziv Građani rezervisan je za sistemskog kupca.";

            if (string.IsNullOrWhiteSpace(adresa))
                return "Unesite adresu kupca.";

            if (string.IsNullOrWhiteSpace(mjesto))
                return "Unesite mjesto kupca.";

            switch (Settings.Default.Country)
            {
                case "RepublikaSrpska":
                case "FederacijaBiH":

                    if (!HasDigits(jib, 13))
                        return "JIB kupca mora sadržavati tačno 13 cifara.";

                    if (!IsValidJib(jib))
                        return "JIB kupca nije ispravan.";

                    if (pdv.Length > 0)
                    {
                        if (!HasDigits(pdv, 12))
                            return "PDV broj kupca mora sadržavati tačno 12 cifara.";

                        if (!IsValidJib("4" + pdv))
                            return "PDV broj kupca nije ispravan.";

                        if (jib[..9] != ("4" + pdv)[..9])
                            return "JIB i PDV broj ne pripadaju istom poslovnom subjektu.";
                    }

                    jbkjs = string.Empty;
                    break;

                case "Srbija":

                    if (jib.StartsWith("12:", StringComparison.Ordinal))
                    {
                        string[] parts = jib.Split(':');

                        if (parts.Length != 3)
                            return "Identifikacija kupca mora sadržavati PIB i JBKJS.";

                        if (jbkjs.Length > 0 && jbkjs != parts[2])
                            return "JBKJS podaci kupca nisu usaglašeni.";

                        jib = parts[1];
                        jbkjs = parts[2];

                        if (jbkjs.Length == 0)
                            return "Unesite JBKJS kupca.";
                    }

                    if (jib.StartsWith("10:", StringComparison.Ordinal))
                        jib = jib[3..];

                    if (jib.Contains(':'))
                    {
                        // Zadržavanje podrške za druge fiskalne identifikacije.
                        int separator = jib.IndexOf(':');

                        if (separator == 0 || separator == jib.Length - 1 ||
                            !jib[..separator].All(c => c >= '0' && c <= '9') ||
                            string.IsNullOrWhiteSpace(jib[(separator + 1)..]))
                            return "Identifikacioni broj kupca nije ispravan.";

                        if (jbkjs.Length > 0)
                            return "Za kupca sa JBKJS potrebno je unijeti PIB.";
                    }
                    else
                    {
                        if (!HasDigits(jib, 9))
                            return "PIB kupca mora sadržavati tačno 9 cifara.";

                        if (!IsValidMod1110(jib))
                            return "PIB kupca nije ispravan.";

                        if (jbkjs.Length > 0 && !HasDigits(jbkjs, 5))
                            return "JBKJS mora sadržavati tačno 5 cifara.";
                    }

                    pdv = string.Empty;
                    break;

                case "Hrvatska":

                    if (!HasDigits(jib, 11))
                        return "OIB kupca mora sadržavati tačno 11 cifara.";

                    if (!IsValidMod1110(jib))
                        return "OIB kupca nije ispravan.";

                    if (pdv.Length > 0 && pdv != "HR" + jib)
                        return "PDV identifikacijski broj mora sadržavati HR i OIB kupca.";

                    jbkjs = string.Empty;
                    break;

                default:

                    return "Država nije ispravno podešena.";
            }

            kupac.Kupac = naziv;
            kupac.Adresa = adresa;
            kupac.Mjesto = mjesto;
            kupac.JIB = jib;
            kupac.PDV = pdv.Length == 0 ? null : pdv;
            kupac.JBKJS = jbkjs.Length == 0 ? null : jbkjs;

            return null;
        }

        private void Save()
        {
            string? error = Validate(Model);

            if (error != null)
            {
                var popup = new MyMessageBox
                {
                    Owner = Application.Current.Windows.OfType<BuyerPopup>().FirstOrDefault(w => w.IsActive),
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                };

                popup.MessageTitle.Text = "PODACI KUPCA";
                popup.MessageText.Text = error;
                popup.ShowDialog();
                return;
            }

            CloseRequested?.Invoke(this, true);
        }

        private void Cancel()
        {
            CloseRequested?.Invoke(this, false);
        }
    }
}