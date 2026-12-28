using Caupo.Fiscal.Common;
using Caupo.Fiscal.Serbia.Helpers;
using Caupo.Fiscal.Serbia.Models;
using Caupo.Models;
using System.Globalization;

namespace Caupo.Fiscal.Serbia
{
    public sealed class SerbiaInvoiceBuilder
    {
        private readonly SerbiaTaxMapper _taxMapper;
        private readonly SerbiaFiscalSettings _settings;

        public SerbiaInvoiceBuilder(SerbiaTaxMapper taxMapper, SerbiaFiscalSettings settings)
        {
            _taxMapper = taxMapper;
            _settings = settings;
        }

        public async Task<SerbiaInvoiceRequest> BuildAsync(
            FiscalRequest request, int localReceiptNumber,
            IReadOnlyCollection<SerbiaTaxRateEntry> activeRates,
            CancellationToken cancellationToken = default)
        {
            if (request.Items.Count == 0)
                throw new FiscalException("Račun nema stavki.");

            string? buyerId = PrepareBuyerId(request.Buyer);

            var items = new List<SerbiaInvoiceItem>();

            foreach (var item in request.Items)
            {
                if (string.IsNullOrWhiteSpace(item.Naziv))
                    throw new FiscalException("Stavka računa nema naziv.");

                decimal quantity = item.Quantity ?? 0m;
                decimal unitPrice = item.UnitPrice ?? 0m;

                if (quantity <= 0m)
                    throw new FiscalException($"Artikal '{item.Naziv}' ima neispravnu količinu.");

                if (unitPrice < 0m)
                    throw new FiscalException($"Artikal '{item.Naziv}' ima neispravnu cijenu.");

                string label = await _taxMapper.GetLabelAsync(item.PoreskaStopa, activeRates, cancellationToken);

                decimal total = RacunStavka.CalculateTotalAmount(quantity, unitPrice);

                items.Add(new SerbiaInvoiceItem
                {
                    Name = item.Naziv.Trim(),
                    Quantity = quantity,
                    UnitPrice = unitPrice,
                    Labels = new List<string> { label },
                    TotalAmount = total,
                    Unit = string.IsNullOrWhiteSpace(item.JedinicaMjereName) ? null : item.JedinicaMjereName
                });
            }

            string? referentDt = request.ReferentDocumentDateTime?
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

            string invoiceType = string.Equals(request.InvoiceType, "Copy", StringComparison.OrdinalIgnoreCase)
                ? "Copy" : _settings.InvoiceType;

            return new SerbiaInvoiceRequest
            {
                DateAndTimeOfIssue = DateTimeOffset.Now,
                Cashier = request.Cashier.Name,
                InvoiceType = invoiceType,
                TransactionType = request.TransactionType,
                InvoiceNumber = localReceiptNumber.ToString(CultureInfo.InvariantCulture),
                BuyerId = buyerId,
                ReferentDocumentNumber = request.ReferentDocumentNumber,
                ReferentDocumentDateTime = referentDt,

                Payment = new List<SerbiaPayment>
                {
                    new SerbiaPayment
                    {
                        Amount = request.TotalAmount,
                        PaymentType = SerbiaPaymentMapper.ToApiValue(request.PaymentType)
                    }
                },

                Items = items
            };
        }

        private static string? PrepareBuyerId(FiscalBuyer? buyer)
        {
            if (buyer == null || buyer.IsCitizen)
                return null;

            string buyerId = buyer.TaxId?.Trim() ?? string.Empty;
            string jbkjs = buyer.Jbkjs?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(buyerId))
                throw new FiscalException($"Kupac '{buyer.Name}' nema unesen PIB ili drugi identifikacioni broj.");

            // Već formatirana identifikacija korisnika javnih sredstava.
            if (buyerId.StartsWith("12:", StringComparison.Ordinal))
            {
                string[] parts = buyerId.Split(':');

                if (parts.Length != 3 || !IsDigits(parts[1], 9) || !IsDigits(parts[2], 5))
                    throw new FiscalException($"Kupac '{buyer.Name}' ima neispravan PIB ili JBKJS.");

                if (jbkjs.Length > 0 && jbkjs != parts[2])
                    throw new FiscalException($"Kupac '{buyer.Name}' ima neusaglašene JBKJS podatke.");

                return buyerId;
            }

            // Ostale već formatirane identifikacije kupaca.
            if (buyerId.Contains(':') && !buyerId.StartsWith("10:", StringComparison.Ordinal))
            {
                if (jbkjs.Length > 0)
                    throw new FiscalException($"Kupac '{buyer.Name}' mora imati PIB ako je unesen JBKJS.");

                return buyerId;
            }

            string pib = buyerId.StartsWith("10:", StringComparison.Ordinal) ? buyerId[3..] : buyerId;

            if (!IsDigits(pib, 9))
                throw new FiscalException($"Kupac '{buyer.Name}' nema ispravan devetocifreni PIB.");

            if (jbkjs.Length == 0)
                return $"10:{pib}";

            if (!IsDigits(jbkjs, 5))
                throw new FiscalException($"Kupac '{buyer.Name}' ima neispravan petocifreni JBKJS.");

            return $"12:{pib}:{jbkjs}";
        }

        private static bool IsDigits(string value, int length) =>
            value.Length == length && value.All(c => c >= '0' && c <= '9');
    }
}