using Caupo.Data;
using Caupo.Fiscal.Common;
using Caupo.Fiscal.Croatia.Models;
using Caupo.Models;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Fiscal.Croatia.Helpers
{
    public sealed class CroatiaTaxCalculator
    {
        private readonly CroatiaFiscalSettings _settings;

        public CroatiaTaxCalculator(CroatiaFiscalSettings settings)
        {
            _settings = settings;
        }

        public Task<IReadOnlyList<CroatiaTaxSummary>> CalculateAsync(
            IReadOnlyList<RacunStavka> items, CancellationToken cancellationToken = default)
        {
            return CalculateAsync(items, _settings.ConsumptionTaxRate, _settings.IsVatRegistered, cancellationToken);
        }

        public async Task<IReadOnlyList<CroatiaTaxSummary>> CalculateAsync(
            IReadOnlyList<RacunStavka> items, decimal pnpRate, bool isVatRegistered,
            CancellationToken cancellationToken = default)
        {
            if (items == null || items.Count == 0)
                return Array.Empty<CroatiaTaxSummary>();

            await using var db = new AppDbContext();

            var taxRates = await db.Set<TblPoreskeStope>()
                .AsNoTracking()
                .ToDictionaryAsync(x => x.IdStope, x => x.Postotak ?? 0m, cancellationToken);

            var totals = new Dictionary<decimal, (decimal Gross, decimal Vat, decimal Pnp, decimal PnpGross, decimal PnpVat)>();

            foreach (var item in items)
            {
                decimal quantity = item.Quantity ?? 0m;
                decimal unitPrice = item.UnitPrice ?? 0m;

                if (quantity <= 0m)
                    throw new FiscalException($"Neispravna količina za stavku '{item.Name}'.");

                if (unitPrice < 0m)
                    throw new FiscalException($"Neispravna cijena za stavku '{item.Name}'.");

                decimal vatRate = 0m;

                if (isVatRegistered && item.PoreskaStopa.HasValue &&
                    !taxRates.TryGetValue(item.PoreskaStopa.Value, out vatRate))
                    throw new FiscalException($"Poreska stopa ID {item.PoreskaStopa.Value} za stavku '{item.Name}' nije pronađena u bazi.");

                decimal itemPnpRate = item.PorezNaPotrosnju ? pnpRate : 0m;

                decimal gross = RacunStavka.CalculateTotalAmount(quantity, unitPrice);
                decimal net = gross * 100m / (100m + vatRate + itemPnpRate);

                decimal vat = net * vatRate / 100m;
                decimal pnp = net * itemPnpRate / 100m;

                totals.TryGetValue(vatRate, out var existing);

                totals[vatRate] = (
                    existing.Gross + gross,
                    existing.Vat + vat,
                    existing.Pnp + pnp,
                    existing.PnpGross + (itemPnpRate > 0m ? gross : 0m),
                    existing.PnpVat + (itemPnpRate > 0m ? vat : 0m));
            }

            var result = new List<CroatiaTaxSummary>();

            decimal totalPnpExact = 0m;
            decimal totalPnpRounded = 0m;
            decimal totalPnpBase = 0m;

            foreach (var group in totals.OrderBy(x => x.Key))
            {
                decimal vat = RoundFiscal(group.Value.Vat);

                // PNP se zaokružuje na nivou računa.
                totalPnpExact += group.Value.Pnp;

                decimal nextPnpRounded = RoundFiscal(totalPnpExact);
                decimal groupPnp = nextPnpRounded - totalPnpRounded;

                totalPnpRounded = nextPnpRounded;
                totalPnpBase += group.Value.PnpGross - RoundFiscal(group.Value.PnpVat) - groupPnp;

                decimal baseAmount = group.Value.Gross - vat - groupPnp;

                if (baseAmount != 0m || vat != 0m)
                {
                    result.Add(new CroatiaTaxSummary
                    {
                        Rate = group.Key,
                        IsConsumptionTax = false,
                        BaseAmount = baseAmount,
                        TaxAmount = vat
                    });
                }
            }

            if (totalPnpBase != 0m || totalPnpRounded != 0m)
            {
                result.Add(new CroatiaTaxSummary
                {
                    Rate = pnpRate,
                    IsConsumptionTax = true,
                    BaseAmount = totalPnpBase,
                    TaxAmount = totalPnpRounded
                });
            }

            return result;
        }

        public Task<IReadOnlyList<CroatiaTaxSummary>> CalculateFromStoredItemsAsync(
            IReadOnlyList<TblRacunStavka> items, decimal pnpRate, bool isVatRegistered,
            CancellationToken cancellationToken = default)
        {
            if (items == null || items.Count == 0)
                return Task.FromResult<IReadOnlyList<CroatiaTaxSummary>>(Array.Empty<CroatiaTaxSummary>());

            var receiptItems = items.Select(x => new RacunStavka
            {
                Name = x.Artikl,
                Quantity = x.Kolicina,
                UnitPrice = x.Cijena,
                PoreskaStopa = x.PoreskaStopa,
                PorezNaPotrosnju = x.PorezNaPotrosnju
            }).ToList();

            return CalculateAsync(receiptItems, pnpRate, isVatRegistered, cancellationToken);
        }

        private static decimal RoundFiscal(decimal amount) =>
            Math.Round(amount, 2, MidpointRounding.AwayFromZero);

        public static MAES.Fiskal.PorezType ToMaesTax(CroatiaTaxSummary tax)
        {
            return new MAES.Fiskal.PorezType
            {
                Stopa = tax.Rate.ToString("F2", CultureInfo.InvariantCulture),
                Osnovica = tax.BaseAmount.ToString("F2", CultureInfo.InvariantCulture),
                Iznos = tax.TaxAmount.ToString("F2", CultureInfo.InvariantCulture)
            };
        }
    }
}