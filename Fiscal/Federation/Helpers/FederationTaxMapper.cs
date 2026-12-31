using Caupo.Fiscal.Common;
using TringVrstePoreskihStopa = global::Tring.Fiscal.Driver.VrstePoreskihStopa;

namespace Caupo.Fiscal.Federation.Helpers
{
    public static class FederationTaxMapper
    {
        public static TringVrstePoreskihStopa ToTring(string? oznaka)
        {
            if (string.IsNullOrWhiteSpace(oznaka))
                throw new FiscalException("Poreska stopa nema definisanu oznaku.");

            string prefix = oznaka.Trim() + "_";

            string? enumName = Enum.GetNames<TringVrstePoreskihStopa>()
                .FirstOrDefault(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

            if (enumName != null && Enum.TryParse<TringVrstePoreskihStopa>(enumName, out var stopa))
                return stopa;

            throw new FiscalException($"Nepoznata poreska oznaka za Federaciju BiH: {oznaka}.");
        }
    }
}