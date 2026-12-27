using static Caupo.Data.DatabaseTables;

namespace Caupo.Fiscal.Common
{
    public sealed class FiscalBuyer
    {
        public string? Name { get; init; }
        public string? TaxId { get; init; }
        public string? VatId { get; init; }
        public string? Address { get; init; }
        public string? City { get; init; }
        public string? Jbkjs { get; init; }

        public bool IsCitizen =>
            string.IsNullOrWhiteSpace(Name) ||
            string.Equals(Name, "Gradjani", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Name, "Građani", StringComparison.OrdinalIgnoreCase);

        public static FiscalBuyer? FromReceipt(TblRacuni receipt)
        {
            if (string.IsNullOrWhiteSpace(receipt.KupacId))
                return null;

            return new FiscalBuyer
            {
                Name = receipt.Kupac,
                TaxId = receipt.KupacId,
                VatId = receipt.KupacPDV,
                Address = receipt.KupacAdresa,
                City = receipt.KupacMjesto
            };
        }
    }
}