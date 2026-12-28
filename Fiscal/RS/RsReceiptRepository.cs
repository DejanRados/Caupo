using Caupo.Data;
using Caupo.Fiscal.Common;
using Caupo.Fiscal.RS.Models;
using Microsoft.EntityFrameworkCore;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Fiscal.RS
{
    public sealed class RsReceiptRepository
    {
        public async Task<int> GetNextLocalReceiptNumberAsync(CancellationToken cancellationToken = default)
        {
            await using var db = new AppDbContext();

            int? max = await db.Racuni.MaxAsync(x => (int?)x.BrojRacuna, cancellationToken);

            return (max ?? 0) + 1;
        }

        public async Task<int> SaveAsync(FiscalRequest request, RsBuiltInvoice builtInvoice, RsFiscalResponse fiscalResponse, CancellationToken cancellationToken = default)
        {
            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var buyer = request.Buyer is { IsCitizen: false } ? request.Buyer : null;

                var receipt = new TblRacuni
                {
                    Datum = fiscalResponse.SdcDateTime ?? builtInvoice.IssueDateTime,
                    DatumFiskalnogDokumenta = builtInvoice.IssueDateTime,
                    Kupac = buyer?.Name ?? "Gradjani",
                    KupacId = builtInvoice.Envelope.InvoiceRequest.BuyerId,
                    KupacAdresa = buyer?.Address,
                    KupacMjesto = buyer?.City,
                    KupacPDV = buyer?.VatId,
                    NacinPlacanja = (int)request.PaymentType,
                    BrojFiskalnogRacuna = fiscalResponse.FiscalReceiptNumber,
                    BrojacFiskalnogRacuna = fiscalResponse.TotalCounter,
                    FiskalniVerificationUrl = fiscalResponse.VerificationUrl,
                    FiskalniJournal = fiscalResponse.Journal,
                    Radnik = request.Cashier.Id.Value.ToString(),
                    Fiskalizovan = fiscalResponse.Fiscalized ? "DA" : "NE",
                    Iznos = request.TotalAmount
                };

                await db.Racuni.AddAsync(receipt, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var item in request.Items)
                {
                    var row = new TblRacunStavka
                    {
                        BrojRacuna = receipt.BrojRacuna,
                        Artikl = item.Name,
                        Sifra = item.Sifra,
                        IdArtikla = item.ArtiklId.Value,
                        Kolicina = item.Quantity ?? 0m,
                        Cijena = item.UnitPrice,
                        PoreskaStopa = item.PoreskaStopa,
                        JedinicaMjere = item.JedinicaMjere,
                        VrstaArtikla = item.Proizvod,
                        Koktel = item.Koktel,
                        ArtiklNormativ = item.Naziv
                    };

                    await db.RacunStavka.AddAsync(row, cancellationToken);
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return receipt.BrojRacuna;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        }

        public async Task<bool> MarkRefundedAsync(string fiscalReceiptNumber, RsFiscalResponse fiscalResponse, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(fiscalReceiptNumber))
                return false;

            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var receipt = await db.Racuni.FirstOrDefaultAsync(x => x.BrojFiskalnogRacuna == fiscalReceiptNumber, cancellationToken);

                if (receipt == null)
                    return false;

                receipt.Reklamiran = "DA";
                receipt.BrojRefundRacuna = fiscalResponse.FiscalReceiptNumber;
                receipt.BrojRacunaHr = fiscalResponse.TotalCounter;
                receipt.Jir = fiscalResponse.VerificationUrl;
                receipt.RefundJournal = fiscalResponse.Journal;
                receipt.DatumRefundRacuna = fiscalResponse.SdcDateTime ?? DateTime.Now;

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return true;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        }
    }
}