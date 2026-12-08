using Caupo.Data;
using Caupo.Fiscal.Common;
using Caupo.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Caupo.Server
{
    public sealed class IzdajRacunHandler
    {
        private readonly LoginHandler _loginHandler;

        public IzdajRacunHandler(LoginHandler loginHandler)
        {
            _loginHandler = loginHandler;
        }

        public void MapEndpoints(WebApplication app)
        {
            app.MapGet("/api/v1/kupci", GetKupciAsync);
            app.MapPost("/api/v1/racuni", IssueDirectReceiptAsync);
            app.MapPost("/api/v1/narudzbe/racun", IssueOrderReceiptAsync);
        }

        // =====================================================
        // KUPCI
        // =====================================================

        private async Task<IResult> GetKupciAsync(HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            await using var db = new AppDbContext();

            var kupci = await db.Kupci.AsNoTracking()
                .Where(x => x.Kupac != null && x.Kupac != "")
                .OrderBy(x => x.Kupac)
                .Select(x => new
                {
                    x.IdKupca,
                    x.Kupac,
                    x.Adresa,
                    x.Mjesto,
                    x.JIB,
                    x.PDV
                })
                .ToListAsync(cancellationToken);

            return Results.Ok(kupci);
        }

        // =====================================================
        // DIREKTNO IZDAVANJE RAČUNA
        // =====================================================

        private async Task<IResult> IssueDirectReceiptAsync(DirectReceiptRequest request,
            HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            if (request.Stavke == null || request.Stavke.Length == 0)
                return Results.BadRequest(new { message = "Račun nema stavki." });

            await ReceiptService.FiscalGate.WaitAsync(cancellationToken);

            try
            {
                FiscalRequest fiscalRequest;

                try
                {
                    fiscalRequest = await ReceiptService.PrepareDirectReceiptAsync(
                        idRadnika, request.IdKupca, request.NacinPlacanja, request.Stavke, cancellationToken);
                }
                catch (FiscalException ex)
                {
                    return Results.BadRequest(new { message = ex.Message });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AuditLogService.WriteTechnical("[HTTP RECEIPT] Greška pri pripremi direktnog računa.", ex);

                    return Results.Json(new { message = "Račun nije moguće pripremiti." },
                        statusCode: StatusCodes.Status500InternalServerError);
                }

                cancellationToken.ThrowIfCancellationRequested();

                FiscalResult result = await ReceiptService.IssueAsync(fiscalRequest);

                string? warning = ReceiptService.BuildFiscalWarning(result);

                if (ReceiptService.CanFinalizeOrder(result) && result.SavedToDatabase)
                {
                    try
                    {
                        await ReceiptService.PrintDirectBlocksAsync(fiscalRequest);
                    }
                    catch (Exception ex)
                    {
                        AuditLogService.WriteTechnical("[HTTP RECEIPT] Račun je izdan, ali obrada blokova nije završena.", ex);

                        warning = AppendWarning(warning,
                            "Račun je izdan, ali blok za kuhinju ili šank nije u potpunosti obrađen.");
                    }
                }

                return BuildResponse(result, warning);
            }
            finally
            {
                ReceiptService.FiscalGate.Release();
            }
        }

        // =====================================================
        // IZDAVANJE RAČUNA IZ NARUDŽBE
        // =====================================================

        private async Task<IResult> IssueOrderReceiptAsync(OrderReceiptRequest request,
            HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            if (string.IsNullOrWhiteSpace(request.Sala))
                return Results.BadRequest(new { message = "Nije odabrana sala." });

            if (request.Stavke == null || request.Stavke.Length == 0)
                return Results.BadRequest(new { message = "Nema odabranih stavki za račun." });

            await ReceiptService.FiscalGate.WaitAsync(cancellationToken);

            try
            {
                ReceiptService.PreparedOrderReceipt prepared;

                try
                {
                    prepared = await ReceiptService.PrepareOrderReceiptAsync(
                        request.Sala, request.IdStola, idRadnika, request.IdKupca,
                        request.NacinPlacanja, request.FullReceipt, request.Stavke, cancellationToken);
                }
                catch (FiscalException ex)
                {
                    return Results.BadRequest(new { message = ex.Message });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AuditLogService.WriteTechnical("[HTTP RECEIPT] Greška pri pripremi računa iz narudžbe.", ex);

                    return Results.Json(new { message = "Račun iz narudžbe nije moguće pripremiti." },
                        statusCode: StatusCodes.Status500InternalServerError);
                }

                cancellationToken.ThrowIfCancellationRequested();

                FiscalResult result = await ReceiptService.IssueAsync(prepared.Request);

                string? warning = ReceiptService.BuildFiscalWarning(result);
                bool orderFinalized = false;

                if (ReceiptService.CanFinalizeOrder(result))
                {
                    try
                    {
                        await ReceiptService.FinalizeOrderAsync(prepared, result);
                        orderFinalized = true;
                    }
                    catch (Exception ex)
                    {
                        AuditLogService.WriteTechnical("[HTTP RECEIPT] Račun je izdan, ali završetak narudžbe nije potvrđen.", ex);

                        warning = AppendWarning(warning,
                            "Račun je izdan, ali narudžba nije pravilno zatvorena. Provjerite stanje na glavnoj kasi.");
                    }
                }

                return BuildResponse(result, warning, orderFinalized);
            }
            finally
            {
                ReceiptService.FiscalGate.Release();
            }
        }

        // =====================================================
        // ODGOVOR KLIJENTU
        // =====================================================

        private static IResult BuildResponse(FiscalResult result, string? warning, bool? orderFinalized = null)
        {
            bool accepted = ReceiptService.CanFinalizeOrder(result);

            string message = result.FiscalizationStatus == FiscalizationStatus.Unknown
                ? "Status računa nije poznat. Provjerite račun na glavnoj kasi."
                : accepted
                    ? "Račun je izdan."
                    : result.ErrorMessage ?? "Račun nije izdan.";

            return Results.Ok(new
            {
                success = accepted,
                fiscalSuccess = result.Success,
                fiscalized = result.Fiscalized,
                savedToDatabase = result.SavedToDatabase,
                printed = result.Printed,
                fiscalizationStatus = result.FiscalizationStatus.ToString(),
                localReceiptNumber = result.LocalReceiptNumber,
                receiptNumber = result.ReceiptNumber,
                fiscalNumber = result.FiscalNumber,
                fiscalDateTime = result.FiscalDateTime,
                orderFinalized,
                message,
                warning
            });
        }

        private static string AppendWarning(string? existing, string message)
        {
            return string.IsNullOrWhiteSpace(existing) ? message : existing + Environment.NewLine + message;
        }

        // =====================================================
        // REQUEST MODELI
        // =====================================================

        public sealed record DirectReceiptRequest(
            int? IdKupca, int NacinPlacanja, ReceiptService.DirectReceiptItem[]? Stavke);

        public sealed record OrderReceiptRequest(
            string? Sala, int IdStola, int? IdKupca, int NacinPlacanja,
            bool FullReceipt, ReceiptService.OrderReceiptItem[]? Stavke);
    }
}