using Caupo.Properties;
using static Caupo.Data.DatabaseTables;
using static Caupo.Helpers.TaxIdValidation;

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
    }
}