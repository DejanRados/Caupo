using Caupo.Data;
using Caupo.Fiscal.Common;
using Caupo.Fiscal.Serbia.Models;
using Microsoft.EntityFrameworkCore;

namespace Caupo.Fiscal.Serbia.Helpers
{
    public sealed class SerbiaTaxMapper
    {
        public async Task<string> GetLabelAsync(
            int? localTaxRateId,
            IReadOnlyCollection<SerbiaTaxRateEntry> activeRates,
            CancellationToken cancellationToken = default)
        {
            if (!localTaxRateId.HasValue)
                throw new FiscalException("Artikal nema definisanu poresku stopu.");

            await using var db = new AppDbContext();

            var localRate = await db.PoreskeStope
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.IdStope == localTaxRateId.Value, cancellationToken);

            if (localRate == null)
                throw new FiscalException($"Poreska stopa ID {localTaxRateId.Value} nije pronađena u bazi.");

            if (string.IsNullOrWhiteSpace(localRate.Oznaka) || !localRate.Postotak.HasValue)
                throw new FiscalException($"Poreska stopa '{localRate.Opis}' nije ispravno definisana.");

            string oznaka = localRate.Oznaka.Trim();
            decimal postotak = localRate.Postotak.Value;

            var rate = activeRates.FirstOrDefault(x =>
                string.Equals(x.Label, oznaka, StringComparison.Ordinal) &&
                x.Rate == postotak);

            if (rate == null)
                throw new FiscalException($"Poreska stopa '{oznaka} - {postotak:0.####}%' nije aktivna u PFR-u.");

            return rate.Label;
        }
    }
}