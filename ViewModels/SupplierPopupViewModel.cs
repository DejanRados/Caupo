using Caupo.Properties;
using static Caupo.Data.DatabaseTables;

namespace Caupo.ViewModels
{
    public class SupplierPopupViewModel
    {
        public TblDobavljaci Dobavljac { get; }

        public bool IsSrbija => Settings.Default.Country == "Srbija";
        public bool IsHrvatska => Settings.Default.Country == "Hrvatska";
        public bool IsBiH => Settings.Default.Country is "RepublikaSrpska" or "FederacijaBiH";

        public string TaxIdLabel => Settings.Default.Country switch
        {
            "Srbija" => "PIB",
            "Hrvatska" => "OIB",
            _ => "JIB"
        };

        public string PdvLabel => IsHrvatska ? "PDV ID (opcionalno)" : "PDV broj";

        public bool ShowPdvNumber => !IsSrbija;

        public SupplierPopupViewModel()
        {
            Dobavljac = new TblDobavljaci();
        }

        public SupplierPopupViewModel(TblDobavljaci d)
        {
            Dobavljac = new TblDobavljaci
            {
                IdDobavljaca = d.IdDobavljaca,
                Dobavljac = d.Dobavljac,
                Adresa = d.Adresa,
                Mjesto = d.Mjesto,
                JIB = d.JIB,
                PDV = d.PDV,
                PDVObveznik = d.PDVObveznik,
                ZR = d.ZR,
                PocetnoStanje = d.PocetnoStanje
            };
        }

        public string? Validate()
        {
            string naziv = Dobavljac.Dobavljac?.Trim() ?? string.Empty;
            string adresa = Dobavljac.Adresa?.Trim() ?? string.Empty;
            string mjesto = Dobavljac.Mjesto?.Trim() ?? string.Empty;
            string jib = Dobavljac.JIB?.Trim() ?? string.Empty;
            string pdv = Dobavljac.PDV?.Trim().ToUpperInvariant() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(naziv))
                return "Unesite naziv dobavljača.";

            if (string.IsNullOrWhiteSpace(adresa))
                return "Unesite adresu dobavljača.";

            if (string.IsNullOrWhiteSpace(mjesto))
                return "Unesite mjesto dobavljača.";

            if (IsBiH)
            {
                if (!HasDigits(jib, 13))
                    return "JIB dobavljača mora sadržavati tačno 13 cifara.";

                if (!IsValidJib(jib))
                    return "JIB dobavljača nije ispravan.";

                if (Dobavljac.PDVObveznik)
                {
                    if (!HasDigits(pdv, 12))
                        return "PDV broj dobavljača mora sadržavati tačno 12 cifara.";

                    if (!IsValidJib("4" + pdv))
                        return "PDV broj dobavljača nije ispravan.";

                    // Provjera pripadnosti istom poslovnom subjektu.
                    // Poslovna jedinica može imati drugačiji završetak JIB-a.
                    if (jib[..9] != ("4" + pdv)[..9])
                        return "JIB i PDV broj ne pripadaju istom poslovnom subjektu.";
                }
                else
                {
                    pdv = string.Empty;
                }
            }
            else if (IsSrbija)
            {
                if (!HasDigits(jib, 9))
                    return "PIB dobavljača mora sadržavati tačno 9 cifara.";

                if (!IsValidMod1110(jib))
                    return "PIB dobavljača nije ispravan.";

                pdv = string.Empty;
            }
            else if (IsHrvatska)
            {
                if (!HasDigits(jib, 11))
                    return "OIB dobavljača mora sadržavati tačno 11 cifara.";

                if (!IsValidMod1110(jib))
                    return "OIB dobavljača nije ispravan.";

                if (!string.IsNullOrWhiteSpace(pdv))
                {
                    if (pdv != "HR" + jib)
                        return "PDV identifikacijski broj mora sadržavati HR i OIB dobavljača.";
                }
            }
            else
            {
                return "Država nije ispravno podešena.";
            }

            Dobavljac.Dobavljac = naziv;
            Dobavljac.Adresa = adresa;
            Dobavljac.Mjesto = mjesto;
            Dobavljac.JIB = jib;
            Dobavljac.PDV = string.IsNullOrEmpty(pdv) ? null : pdv;

            return null;
        }

        private static bool HasDigits(string value, int length)
        {
            return value.Length == length &&
                   value.All(c => c >= '0' && c <= '9') &&
                   value.Any(c => c != '0');
        }

        // PIB Srbije i OIB Hrvatske - ISO 7064 MOD 11,10

        private static bool IsValidMod1110(string value)
        {
            int kontrola = 10;

            for (int i = 0; i < value.Length - 1; i++)
            {
                kontrola = (kontrola + value[i] - '0') % 10;

                if (kontrola == 0)
                    kontrola = 10;

                kontrola = kontrola * 2 % 11;
            }

            return (11 - kontrola) % 10 == value[^1] - '0';
        }

        // JIB Bosne i Hercegovine

        private static bool IsValidJib(string value)
        {
            if (!HasDigits(value, 13))
                return false;

            // Identifikacioni brojevi koje dodjeljuje UIO.
            if (value.StartsWith("41", StringComparison.Ordinal))
                return true;

            int grupa = int.Parse(value[..2]);

            if (grupa < 42 || grupa > 49)
                return false;

            int suma = 0;

            for (int i = 0; i < 12; i++)
                suma += (value[i] - '0') * (7 - i % 6);

            int kontrola = 11 - suma % 11;

            if (kontrola >= 10)
                kontrola = 0;

            if (kontrola != value[12] - '0')
                return false;

            // RS samostalni preduzetnici imaju dodatnu kontrolnu cifru.
            if (grupa == 45)
            {
                suma = 0;

                for (int i = 0; i < 8; i++)
                    suma += (value[i] - '0') * (9 - i);

                kontrola = 11 - suma % 11;

                if (kontrola >= 10)
                    kontrola = 0;

                if (kontrola != value[8] - '0')
                    return false;
            }

            return true;
        }
    }
}