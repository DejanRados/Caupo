using Caupo.Data;
using Microsoft.EntityFrameworkCore;
using Caupo.Fiscal.Common;
using Caupo.Fiscal.Croatia.Helpers;
using Caupo.Fiscal.Croatia.Models;
using MAES.Fiskal;
using System.Globalization;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Fiscal.Croatia
{
    public sealed class CroatiaInvoiceBuilder
    {
        private const string DateFormatLong = "dd.MM.yyyyTHH:mm:ss";

        private readonly CroatiaFiscalSettings _settings;
        private readonly CroatiaTaxCalculator _taxCalculator;

        public CroatiaInvoiceBuilder(CroatiaFiscalSettings settings)
        {
            _settings = settings;
            _taxCalculator = new CroatiaTaxCalculator(settings);
        }

        public async Task<CroatiaBuiltInvoice> BuildAsync(
            FiscalRequest request, int localReceiptNumber, CancellationToken cancellationToken = default)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            if (request.Items == null || request.Items.Count == 0)
                throw new FiscalException("Račun nema stavki.");

            FiscalBuyer? buyer = PrepareBuyer(request.Buyer, request.PaymentType);

            DateTime issueDateTime = DateTime.Now;
            bool isVatRegistered = _settings.IsVatRegistered;

            var taxes = await _taxCalculator.CalculateAsync(
                request.Items, _settings.ConsumptionTaxRate, isVatRegistered, cancellationToken);

            var vat = taxes.Where(x => !x.IsConsumptionTax)
                .Select(CroatiaTaxCalculator.ToMaesTax).ToArray();

            var consumptionTax = taxes.Where(x => x.IsConsumptionTax)
                .Select(CroatiaTaxCalculator.ToMaesTax).ToArray();

            OznakaSlijednostiType sequence =
                string.Equals(_settings.SequenceSetting, "Poslovni prostor", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(_settings.SequenceSetting, "Na nivou poslovnog prostora", StringComparison.OrdinalIgnoreCase)
                    ? OznakaSlijednostiType.P : OznakaSlijednostiType.N;

            var invoice = new RacunType
            {
                BrRac = new BrojRacunaType
                {
                    BrOznRac = localReceiptNumber.ToString(CultureInfo.InvariantCulture),
                    OznPosPr = _settings.BusinessPremise,
                    OznNapUr = _settings.CashRegister
                },
                DatVrijeme = issueDateTime.ToString(DateFormatLong, CultureInfo.InvariantCulture),
                IznosUkupno = request.TotalAmount.ToString("F2", CultureInfo.InvariantCulture),
                NakDost = false,
                Oib = _settings.Oib,
                OibOper = request.Cashier.IdentificationNumber ?? string.Empty,
                OznSlijed = sequence,
                Pdv = isVatRegistered && vat.Length > 0 ? vat : null,
                Pnp = consumptionTax.Length > 0 ? consumptionTax : null,
                USustPdv = isVatRegistered,
                NacinPlac = CroatiaPaymentMapper.ToMaes(request.PaymentType),
                OibPrimateljaRacuna = buyer?.TaxId
            };

            string receiptNumberHr = $"{localReceiptNumber}/{_settings.BusinessPremise}/{_settings.CashRegister}";

            return new CroatiaBuiltInvoice
            {
                Invoice = invoice,
                LocalReceiptNumber = localReceiptNumber,
                ReceiptNumberHr = receiptNumberHr,
                IssueDateTime = issueDateTime,
                Taxes = taxes,
                TotalAmount = request.TotalAmount,
                Buyer = buyer
            };
        }

        public async Task<CroatiaBuiltInvoice> BuildStornoAsync(
            TblRacuni originalReceipt, IReadOnlyList<TblRacunStavka> originalItems,
            int newLocalReceiptNumber, string workerOib, CancellationToken cancellationToken = default)
        {
            if (originalReceipt == null)
                throw new ArgumentNullException(nameof(originalReceipt));

            if (originalItems == null || originalItems.Count == 0)
                throw new FiscalException("Originalni račun nema spremljenih stavki.");

            if (newLocalReceiptNumber <= 0)
                throw new FiscalException("Neispravan broj storno računa.");

            if (string.IsNullOrWhiteSpace(workerOib))
                throw new FiscalException("Radnik koji radi storno nema upisan OIB.");

            FiscalBuyer? buyer = FiscalBuyer.FromReceipt(originalReceipt);

            bool isVatRegistered = _settings.IsVatRegistered;
            decimal pnpRate = originalReceipt.PorezNaPotrosnjuStopa ?? 0m;

            IReadOnlyList<CroatiaTaxSummary> originalTaxes =
                await _taxCalculator.CalculateFromStoredItemsAsync(
                    originalItems, pnpRate, isVatRegistered, cancellationToken);

            IReadOnlyList<CroatiaTaxSummary> stornoTaxes = originalTaxes
                .Select(x => new CroatiaTaxSummary
                {
                    Rate = x.Rate,
                    IsConsumptionTax = x.IsConsumptionTax,
                    BaseAmount = -Math.Abs(x.BaseAmount),
                    TaxAmount = -Math.Abs(x.TaxAmount)
                }).ToList();

            var vat = stornoTaxes.Where(x => !x.IsConsumptionTax)
                .Select(CroatiaTaxCalculator.ToMaesTax).ToArray();

            var consumptionTax = stornoTaxes.Where(x => x.IsConsumptionTax)
                .Select(CroatiaTaxCalculator.ToMaesTax).ToArray();

            OznakaSlijednostiType sequence =
                string.Equals(_settings.SequenceSetting, "Poslovni prostor", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(_settings.SequenceSetting, "Na nivou poslovnog prostora", StringComparison.OrdinalIgnoreCase)
                    ? OznakaSlijednostiType.P : OznakaSlijednostiType.N;

            decimal originalTotal = originalItems.Sum(x => x.Iznos ?? 0m);
            decimal stornoTotal = -Math.Abs(originalTotal);

            DateTime issueDateTime = DateTime.Now;

            var invoice = new RacunType
            {
                BrRac = new BrojRacunaType
                {
                    BrOznRac = newLocalReceiptNumber.ToString(CultureInfo.InvariantCulture),
                    OznPosPr = _settings.BusinessPremise,
                    OznNapUr = _settings.CashRegister
                },
                DatVrijeme = issueDateTime.ToString(DateFormatLong, CultureInfo.InvariantCulture),
                IznosUkupno = stornoTotal.ToString("F2", CultureInfo.InvariantCulture),
                NakDost = false,
                Oib = _settings.Oib,
                OibOper = workerOib,
                OznSlijed = sequence,
                Pdv = isVatRegistered && vat.Length > 0 ? vat : null,
                Pnp = consumptionTax.Length > 0 ? consumptionTax : null,
                USustPdv = isVatRegistered,
                NacinPlac = CroatiaPaymentMapper.ToMaes((FiscalPaymentType)originalReceipt.NacinPlacanja),
                OibPrimateljaRacuna = buyer?.TaxId
            };

            string receiptNumberHr = $"{newLocalReceiptNumber}/{_settings.BusinessPremise}/{_settings.CashRegister}";

            return new CroatiaBuiltInvoice
            {
                Invoice = invoice,
                LocalReceiptNumber = newLocalReceiptNumber,
                ReceiptNumberHr = receiptNumberHr,
                IssueDateTime = issueDateTime,
                Taxes = stornoTaxes,
                TotalAmount = stornoTotal,
                Buyer = buyer
            };
        }

        public async Task<CroatiaBuiltInvoice> BuildSubsequentAsync(
            TblRacuni receipt, IReadOnlyList<TblRacunStavka> items,
            CancellationToken cancellationToken = default)
        {
            if (receipt == null)
                throw new ArgumentNullException(nameof(receipt));

            if (items == null || items.Count == 0)
                throw new FiscalException("Račun nema spremljenih stavki.");

            if (string.IsNullOrWhiteSpace(receipt.BrojRacunaHr))
                throw new FiscalException("Račun nema hrvatski broj računa.");

            if (string.IsNullOrWhiteSpace(receipt.Zki))
                throw new FiscalException("Račun nema originalni ZKI.");

            if (string.IsNullOrWhiteSpace(receipt.Radnik))
                throw new FiscalException("Račun nema spremljenog radnika.");

            if (!int.TryParse(receipt.Radnik, out int workerId))
                throw new FiscalException($"Neispravan ID radnika na računu {receipt.BrojRacuna}.");

            FiscalBuyer? buyer = FiscalBuyer.FromReceipt(receipt);

            await using var db = new AppDbContext();

            TblRadnici? worker = await db.Radnici.AsNoTracking()
                .FirstOrDefaultAsync(x => x.IdRadnika == workerId, cancellationToken);

            if (worker == null)
                throw new FiscalException($"Radnik sa ID-em {workerId} nije pronađen.");

            if (string.IsNullOrWhiteSpace(worker.IB))
                throw new FiscalException($"Radnik {worker.Radnik} nema upisan OIB.");

            string[] numberParts = receipt.BrojRacunaHr.Split('/');

            if (numberParts.Length != 3 ||
                string.IsNullOrWhiteSpace(numberParts[0]) ||
                string.IsNullOrWhiteSpace(numberParts[1]) ||
                string.IsNullOrWhiteSpace(numberParts[2]))
            {
                throw new FiscalException($"Neispravan hrvatski broj računa: {receipt.BrojRacunaHr}");
            }

            bool isStorno = string.Equals(receipt.TipRacuna, "Storno", StringComparison.OrdinalIgnoreCase);
            bool isVatRegistered = _settings.IsVatRegistered;

            decimal pnpRate = receipt.PorezNaPotrosnjuStopa ?? 0m;

            IReadOnlyList<CroatiaTaxSummary> taxes;

            if (isStorno)
            {
                var positiveItems = items.Select(x => new TblRacunStavka
                {
                    BrojRacuna = x.BrojRacuna,
                    Artikl = x.Artikl,
                    Sifra = x.Sifra,
                    Kolicina = Math.Abs(x.Kolicina ?? 0m),
                    Cijena = x.Cijena,
                    PoreskaStopa = x.PoreskaStopa,
                    PorezNaPotrosnju = x.PorezNaPotrosnju,
                    JedinicaMjere = x.JedinicaMjere,
                    VrstaArtikla = x.VrstaArtikla,
                    ArtiklNormativ = x.ArtiklNormativ
                }).ToList();

                IReadOnlyList<CroatiaTaxSummary> positiveTaxes =
                    await _taxCalculator.CalculateFromStoredItemsAsync(
                        positiveItems, pnpRate, isVatRegistered, cancellationToken);

                taxes = positiveTaxes.Select(x => new CroatiaTaxSummary
                {
                    Rate = x.Rate,
                    IsConsumptionTax = x.IsConsumptionTax,
                    BaseAmount = -Math.Abs(x.BaseAmount),
                    TaxAmount = -Math.Abs(x.TaxAmount)
                }).ToList();
            }
            else
            {
                taxes = await _taxCalculator.CalculateFromStoredItemsAsync(
                    items, pnpRate, isVatRegistered, cancellationToken);
            }

            var vat = taxes.Where(x => !x.IsConsumptionTax)
                .Select(CroatiaTaxCalculator.ToMaesTax).ToArray();

            var consumptionTax = taxes.Where(x => x.IsConsumptionTax)
                .Select(CroatiaTaxCalculator.ToMaesTax).ToArray();

            OznakaSlijednostiType sequence =
                string.Equals(_settings.SequenceSetting, "Poslovni prostor", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(_settings.SequenceSetting, "Na nivou poslovnog prostora", StringComparison.OrdinalIgnoreCase)
                    ? OznakaSlijednostiType.P : OznakaSlijednostiType.N;

            decimal totalAmount = items.Sum(x => x.Iznos ?? 0m);

            if (isStorno)
                totalAmount = -Math.Abs(totalAmount);

            var invoice = new RacunType
            {
                BrRac = new BrojRacunaType
                {
                    BrOznRac = numberParts[0],
                    OznPosPr = numberParts[1],
                    OznNapUr = numberParts[2]
                },
                DatVrijeme = receipt.Datum.ToString(DateFormatLong, CultureInfo.InvariantCulture),
                IznosUkupno = totalAmount.ToString("F2", CultureInfo.InvariantCulture),
                NakDost = true,
                Oib = _settings.Oib,
                OibOper = worker.IB,
                OznSlijed = sequence,
                Pdv = isVatRegistered && vat.Length > 0 ? vat : null,
                Pnp = consumptionTax.Length > 0 ? consumptionTax : null,
                USustPdv = isVatRegistered,
                NacinPlac = CroatiaPaymentMapper.ToMaes((FiscalPaymentType)receipt.NacinPlacanja),
                ZastKod = receipt.Zki,
                OibPrimateljaRacuna = buyer?.TaxId
            };

            return new CroatiaBuiltInvoice
            {
                Invoice = invoice,
                LocalReceiptNumber = receipt.BrojRacuna,
                ReceiptNumberHr = receipt.BrojRacunaHr,
                IssueDateTime = receipt.Datum,
                Taxes = taxes,
                TotalAmount = totalAmount,
                Buyer = buyer
            };
        }

        private static FiscalBuyer? PrepareBuyer(FiscalBuyer? buyer, FiscalPaymentType paymentType)
        {
            if (buyer == null || buyer.IsCitizen)
                return null;

            if (paymentType != FiscalPaymentType.Cash && paymentType != FiscalPaymentType.Card)
                throw new FiscalException("Račun na pravno lice može se izdati ovim postupkom samo za plaćanje gotovinom ili karticom.");

            string oib = buyer.TaxId?.Trim() ?? string.Empty;

            if (!IsValidOib(oib))
                throw new FiscalException($"Kupac {buyer.Name} nema ispravan OIB.");

            if (string.IsNullOrWhiteSpace(buyer.Address) || string.IsNullOrWhiteSpace(buyer.City))
                throw new FiscalException($"Kupac {buyer.Name} nema upisanu adresu ili mjesto.");

            return new FiscalBuyer
            {
                Name = buyer.Name,
                TaxId = oib,
                VatId = buyer.VatId,
                Address = buyer.Address,
                City = buyer.City
            };
        }

        private static bool IsValidOib(string oib)
        {
            if (oib.Length != 11 || oib.Any(c => c < '0' || c > '9'))
                return false;

            int value = 10;

            for (int i = 0; i < 10; i++)
            {
                value = (value + oib[i] - '0') % 10;

                if (value == 0)
                    value = 10;

                value = value * 2 % 11;
            }

            int checkDigit = (11 - value) % 10;

            return checkDigit == oib[10] - '0';
        }
    }
}