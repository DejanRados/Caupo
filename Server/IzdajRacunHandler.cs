using Caupo.Data;
using Caupo.Fiscal.Common;
using Caupo.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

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
            app.MapGet("/api/v1/racuni/status/{requestId:guid}", GetReceiptStatusAsync);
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

        private async Task<IResult> IssueDirectReceiptAsync(DirectReceiptRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            if (request.Stavke == null || request.Stavke.Length == 0)
                return Results.BadRequest(new { message = "Račun nema stavki." });

            if (request.RequestId == Guid.Empty)
                return Results.BadRequest(new { message = "Nedostaje identifikator zahtjeva za račun." });

            await ReceiptService.FiscalGate.WaitAsync(cancellationToken);

            try
            {
                if (!_loginHandler.TryGetWorkerId(context, out _))
                    return Results.Unauthorized();

                var cache = context.RequestServices.GetRequiredService<IMemoryCache>();
                string key = ReceiptKey(context, request.RequestId);

                if (cache.TryGetValue(key, out IResult? previous) && previous != null)
                {
                    Debug.WriteLine($"[HTTP RECEIPT] Ponovljen zahtjev {request.RequestId:N}. Vraćam prethodni rezultat.");
                    return previous;
                }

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
                    return Results.Json(new { message = "Račun nije moguće pripremiti." }, statusCode: StatusCodes.Status500InternalServerError);
                }

                cancellationToken.ThrowIfCancellationRequested();

                RememberUnconfirmedReceipt(cache, key);
                Debug.WriteLine($"[HTTP RECEIPT] Obrada zahtjeva {request.RequestId:N}.");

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

                        warning = AppendWarning(warning, "Račun je izdan, ali blok za kuhinju ili šank nije u potpunosti obrađen.");
                    }
                }

                return RememberReceipt(cache, key, BuildResponse(result, warning));
            }
            finally
            {
                ReceiptService.FiscalGate.Release();
            }
        }

        // =====================================================
        // IZDAVANJE RAČUNA IZ NARUDŽBE
        // =====================================================

        private async Task<IResult> IssueOrderReceiptAsync(OrderReceiptRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            if (string.IsNullOrWhiteSpace(request.Sala))
                return Results.BadRequest(new { message = "Nije odabrana sala." });

            if (request.Stavke == null || request.Stavke.Length == 0)
                return Results.BadRequest(new { message = "Nema odabranih stavki za račun." });

            if (request.RequestId == Guid.Empty)
                return Results.BadRequest(new { message = "Nedostaje identifikator zahtjeva za račun." });

            await ReceiptService.FiscalGate.WaitAsync(cancellationToken);

            try
            {
                if (!_loginHandler.TryGetWorkerId(context, out _))
                    return Results.Unauthorized();

                var cache = context.RequestServices.GetRequiredService<IMemoryCache>();
                string key = ReceiptKey(context, request.RequestId);

                if (cache.TryGetValue(key, out IResult? previous) && previous != null)
                {
                    Debug.WriteLine($"[HTTP RECEIPT] Ponovljen zahtjev {request.RequestId:N}. Vraćam prethodni rezultat.");
                    return previous;
                }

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
                    return Results.Json(new { message = "Račun iz narudžbe nije moguće pripremiti." }, statusCode: StatusCodes.Status500InternalServerError);
                }

                cancellationToken.ThrowIfCancellationRequested();

                RememberUnconfirmedReceipt(cache, key);
                Debug.WriteLine($"[HTTP RECEIPT] Obrada zahtjeva {request.RequestId:N}.");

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

                        warning = AppendWarning(warning, "Račun je izdan, ali narudžba nije pravilno zatvorena. Provjerite stanje na glavnoj kasi.");
                    }
                }

                return RememberReceipt(cache, key, BuildResponse(result, warning, orderFinalized));
            }
            finally
            {
                ReceiptService.FiscalGate.Release();
            }
        }

        // =====================================================
        // PROVJERA STATUSA RAČUNA
        // =====================================================

        private async Task<IResult> GetReceiptStatusAsync(Guid requestId, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            await ReceiptService.FiscalGate.WaitAsync(cancellationToken);

            try
            {
                if (!_loginHandler.TryGetWorkerId(context, out _))
                    return Results.Unauthorized();

                var cache = context.RequestServices.GetRequiredService<IMemoryCache>();
                string key = ReceiptKey(context, requestId);

                if (!cache.TryGetValue(key, out IResult? result) || result == null)
                    return Results.NotFound();

                Debug.WriteLine($"[HTTP RECEIPT] Provjera statusa {requestId:N}. Vraćam spremljeni rezultat.");

                return result;
            }
            finally
            {
                ReceiptService.FiscalGate.Release();
            }
        }

        // =====================================================
        // ODGOVOR KLIJENTU
        // =====================================================

        private static string ReceiptKey(HttpContext context, Guid requestId) =>
            $"receipt-result:{LoginHandler.GetToken(context)}:{requestId:N}";

        private static void RememberUnconfirmedReceipt(IMemoryCache cache, string key) =>
            RememberReceipt(cache, key, Results.Ok(new
            {
                success = false,
                fiscalizationStatus = FiscalizationStatus.Unknown.ToString(),
                message = "Status računa nije poznat. Provjerite račun na glavnoj kasi."
            }));

        private static IResult RememberReceipt(IMemoryCache cache, string key, IResult result)
        {
            cache.Set(key, result, TimeSpan.FromHours(12));
            return result;
        }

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

        private static string AppendWarning(string? existing, string message) =>
            string.IsNullOrWhiteSpace(existing) ? message : existing + Environment.NewLine + message;

        // =====================================================
        // REQUEST MODELI
        // =====================================================

        public sealed record DirectReceiptRequest(
            Guid RequestId, int? IdKupca, int NacinPlacanja, ReceiptService.DirectReceiptItem[]? Stavke);

        public sealed record OrderReceiptRequest(
            Guid RequestId, string? Sala, int IdStola, int? IdKupca, int NacinPlacanja,
            bool FullReceipt, ReceiptService.OrderReceiptItem[]? Stavke);
    }
}