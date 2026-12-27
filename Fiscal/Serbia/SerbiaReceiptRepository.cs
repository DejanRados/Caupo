using Caupo.Data;
using Caupo.Fiscal.Common;
using Caupo.Fiscal.Serbia.Models;
using Microsoft.EntityFrameworkCore;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Fiscal.Serbia
{
    public sealed class SerbiaReceiptRepository
    {
        public async Task<int> GetNextLocalReceiptNumberAsync(CancellationToken cancellationToken = default)
        {
            await using var db = new AppDbContext();

            int? max = await db.Racuni.MaxAsync(x => (int?)x.BrojRacuna, cancellationToken);

            return (max ?? 0) + 1;
        }

        public async Task<int> SaveAsync(FiscalRequest request, SerbiaInvoiceRequest invoice,
            SerbiaInvoiceResponse response, CancellationToken cancellationToken = default)
        {
            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                bool isBusinessBuyer = request.Buyer != null && !request.Buyer.IsCitizen;

                var racun = new TblRacuni
                {
                    Datum = response.SdcDateTime?.LocalDateTime ?? DateTime.Now,
                    DatumFiskalnogDokumenta = invoice.DateAndTimeOfIssue.LocalDateTime,
                    Kupac = isBusinessBuyer ? request.Buyer!.Name : "Gradjani",
                    KupacId = isBusinessBuyer ? invoice.BuyerId : null,
                    KupacAdresa = isBusinessBuyer ? request.Buyer!.Address : null,
                    KupacMjesto = isBusinessBuyer ? request.Buyer!.City : null,
                    KupacPDV = isBusinessBuyer ? request.Buyer!.VatId : null,
                    NacinPlacanja = (int)request.PaymentType,
                    BrojFiskalnogRacuna = response.InvoiceNumber,
                    BrojacFiskalnogRacuna = response.InvoiceCounter,
                    FiskalniVerificationUrl = response.VerificationUrl,
                    FiskalniJournal = response.Journal,
                    Radnik = request.Cashier.Id.Value.ToString(),
                    Fiskalizovan = "DA",
                    Iznos = request.TotalAmount
                };

                await db.Racuni.AddAsync(racun, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);

                foreach (var item in request.Items)
                {
                    var dbItem = new TblRacunStavka
                    {
                        BrojRacuna = racun.BrojRacuna,
                        Artikl = item.Name,
                        IdArtikla = item.ArtiklId.Value,
                        Sifra = item.Sifra,
                        Kolicina = item.Quantity ?? 0m,
                        Cijena = item.UnitPrice,
                        PoreskaStopa = item.PoreskaStopa,
                        JedinicaMjere = item.JedinicaMjere,
                        VrstaArtikla = item.Proizvod,
                        Koktel = item.Koktel,
                        ArtiklNormativ = item.Naziv
                    };

                    await db.RacunStavka.AddAsync(dbItem, cancellationToken);
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return racun.BrojRacuna;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        }

        public async Task MarkRefundedAsync(FiscalRequest request, SerbiaInvoiceResponse response,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(request.ReferentDocumentNumber))
                throw new FiscalException("Refund nema referentni broj originalnog fiskalnog računa.");

            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var racun = await db.Racuni.FirstOrDefaultAsync(
                    x => x.BrojFiskalnogRacuna == request.ReferentDocumentNumber, cancellationToken);

                if (racun == null)
                    throw new FiscalException($"Originalni račun {request.ReferentDocumentNumber} nije pronađen u lokalnoj bazi.");

                racun.Reklamiran = "DA";
                racun.BrojRefundRacuna = response.InvoiceNumber;
                racun.BrojRacunaHr = response.InvoiceCounter;
                racun.DatumRefundRacuna = response.SdcDateTime?.LocalDateTime ?? DateTime.Now;
                racun.Jir = response.VerificationUrl;
                racun.RefundJournal = response.Journal;

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        }
    }
}