using Caupo.Data;
using Caupo.Models;
using Caupo.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

namespace Caupo.Server
{
    public sealed class OrdersHandler
    {
        private readonly LoginHandler _loginHandler;
        private static readonly object OrderRequestsLock = new();

        public OrdersHandler(LoginHandler loginHandler)
        {
            _loginHandler = loginHandler;
        }

        public void MapEndpoints(WebApplication app)
        {
            app.MapGet("/api/v1/sale", GetSale);
            app.MapGet("/api/v1/stolovi", GetStoloviAsync);
            app.MapGet("/api/v1/konobari", GetWaitersAsync);
            app.MapGet("/api/v1/narudzbe/{sala}/{idStola:int}", GetOrderAsync);
            app.MapPost("/api/v1/narudzbe/dodaj", AddOrderAsync);
            app.MapGet("/api/v1/narudzbe/status/{requestId:guid}", GetOrderStatusAsync);
            app.MapPost("/api/v1/narudzbe/prebaci", MoveOrderAsync);
            app.MapPost("/api/v1/narudzbe/spoji", MergeOrdersAsync).RequireRateLimiting("login");
            app.MapPost("/api/v1/narudzbe/promijeni-konobara", ChangeWaiterAsync).RequireRateLimiting("login");
        }

        // =====================================================
        // RASPORED SALA I STOLOVA
        // =====================================================

        private IResult GetSale(HttpContext context)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            return Results.Ok(OrdersService.LoadLayout() ?? []);
        }

        // =====================================================
        // ZAUZETOST STOLOVA
        // =====================================================

        private async Task<IResult> GetStoloviAsync(HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            return Results.Ok(await OrdersService.LoadOccupiedTablesAsync(cancellationToken));
        }

        // =====================================================
        // LISTA KONOBARA
        // =====================================================

        private async Task<IResult> GetWaitersAsync(HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            await using var db = new AppDbContext();

            var radnici = await db.Radnici.AsNoTracking()
                .Where(x => x.Aktivan && x.IdRadnika != idRadnika)
                .OrderBy(x => x.Radnik)
                .Select(x => new { x.IdRadnika, x.Radnik })
                .ToListAsync(cancellationToken);

            return Results.Ok(radnici);
        }

        // =====================================================
        // UČITAVANJE NARUDŽBE
        // =====================================================

        private async Task<IResult> GetOrderAsync(string sala, int idStola, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            if (!OrdersService.TableExists(sala, idStola))
                return Results.NotFound(new { message = "Odabrani sto ne postoji." });

            var stavke = await OrdersService.LoadOrderAsync(sala, idStola, cancellationToken);

            if (OrdersService.BelongsToOtherWaiter(stavke, idRadnika))
            {
                return Results.Json(new
                {
                    message = "Niste kreirali ovu narudžbu. Sto ne pripada Vama."
                }, statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Ok(new
            {
                sala,
                idStola,
                zauzet = stavke.Count > 0,
                total = stavke.Sum(x => (x.UnitPrice ?? 0m) * (x.Quantity ?? 0m)),
                stavke
            });
        }

        // =====================================================
        // PRIJEM ZAHTJEVA ZA NARUDŽBU
        // =====================================================

        private async Task<IResult> AddOrderAsync(AddOrderRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            if (request.RequestId == Guid.Empty)
                return Results.BadRequest(new { message = "Nedostaje identifikator zahtjeva za narudžbu." });

            cancellationToken.ThrowIfCancellationRequested();

            var cache = context.RequestServices.GetRequiredService<IMemoryCache>();
            string key = OrderRequestKey(context, request.RequestId);
            TaskCompletionSource<IResult>? completion = null;
            Task<IResult> resultTask;

            lock (OrderRequestsLock)
            {
                if (cache.TryGetValue(key, out Task<IResult>? previous) && previous != null)
                    resultTask = previous;
                else
                {
                    completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    resultTask = completion.Task;
                    cache.Set(key, resultTask, TimeSpan.FromHours(12));
                }
            }

            if (completion == null)
            {
                Debug.WriteLine($"[HTTP ORDER] Ponovljen zahtjev {request.RequestId:N}. Vraćam prethodni rezultat.");
                return await resultTask.WaitAsync(cancellationToken);
            }

            IResult result;

            try
            {
                Debug.WriteLine($"[HTTP ORDER] Obrada zahtjeva {request.RequestId:N}.");
                result = await ProcessOrderAsync(request, idRadnika, CancellationToken.None);
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[HTTP ORDER] Obrada narudžbe nije potvrđena.", ex);
                result = UnknownOrderResult();
            }

            completion.TrySetResult(result);
            return result;
        }

        // =====================================================
        // PROVJERA STATUSA NARUDŽBE
        // =====================================================

        private async Task<IResult> GetOrderStatusAsync(Guid requestId, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            var cache = context.RequestServices.GetRequiredService<IMemoryCache>();
            string key = OrderRequestKey(context, requestId);

            if (!cache.TryGetValue(key, out Task<IResult>? result) || result == null)
                return Results.NotFound(new { notReceived = true });

            Debug.WriteLine($"[HTTP ORDER] Provjera statusa {requestId:N}.");
            return await result.WaitAsync(cancellationToken);
        }

        private static string OrderRequestKey(HttpContext context, Guid requestId) =>
            $"order-result:{LoginHandler.GetToken(context)}:{requestId:N}";

        private static IResult UnknownOrderResult() => Results.Json(new
        {
            unknown = true,
            message = "Spremanje narudžbe nije potvrđeno. Provjerite stanje stola na glavnoj kasi."
        }, statusCode: StatusCodes.Status500InternalServerError);

        // =====================================================
        // SPREMANJE NOVE NARUDŽBE ILI TURE
        // =====================================================

        private async Task<IResult> ProcessOrderAsync(AddOrderRequest request, int idRadnika, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.Sala))
                return Results.BadRequest(new { message = "Nije odabrana sala." });

            var sto = OrdersService.FindTable(request.Sala, request.IdStola);

            if (sto == null)
                return Results.NotFound(new { message = "Odabrani sto ne postoji." });

            if (request.Stavke == null || request.Stavke.Length == 0)
                return Results.BadRequest(new { message = "Narudžba nema stavki." });

            if (request.Stavke.Any(x => x == null || x.IdArtikla <= 0 || x.Quantity <= 0))
                return Results.BadRequest(new { message = "Narudžba sadrži neispravnu stavku ili količinu." });

            await using var db = new AppDbContext();

            var radnik = await db.Radnici.AsNoTracking()
                .Where(x => x.Aktivan && x.IdRadnika == idRadnika)
                .Select(x => new { x.IdRadnika, x.Radnik })
                .FirstOrDefaultAsync(cancellationToken);

            if (radnik == null)
                return Results.Unauthorized();

            int[] ids = request.Stavke.Select(x => x.IdArtikla).Distinct().ToArray();

            var artikli = await db.Artikli.AsNoTracking()
                .Where(x => x.Aktivan && ids.Contains(x.IdArtikla))
                .Select(x => new
                {
                    x.IdArtikla,
                    x.Artikl,
                    x.Sifra,
                    x.ArtiklNormativ,
                    x.Cijena,
                    x.VrstaArtikla,
                    x.JedinicaMjere,
                    x.PoreskaStopa,
                    x.PorezNaPotrosnju,
                    x.Koktel
                })
                .ToDictionaryAsync(x => x.IdArtikla, cancellationToken);

            var stavke = new List<RacunStavka>();

            foreach (var item in request.Stavke)
            {
                if (!artikli.TryGetValue(item.IdArtikla, out var artikl))
                    return Results.BadRequest(new { message = "Jedan od odabranih artikala više nije dostupan." });

                if (!artikl.Cijena.HasValue)
                    return Results.BadRequest(new { message = $"Artikl '{artikl.Artikl}' nema definisanu cijenu." });

                stavke.Add(new RacunStavka
                {
                    ArtiklId = artikl.IdArtikla,
                    Name = artikl.Artikl,
                    Sifra = artikl.Sifra,
                    Naziv = artikl.ArtiklNormativ,
                    UnitPrice = artikl.Cijena,
                    Proizvod = artikl.VrstaArtikla,
                    JedinicaMjere = artikl.JedinicaMjere,
                    Quantity = item.Quantity,
                    PoreskaStopa = artikl.PoreskaStopa,
                    PorezNaPotrosnju = artikl.PorezNaPotrosnju,
                    Koktel = artikl.Koktel,
                    Note = item.Note
                });
            }

            int? tura;

            try
            {
                tura = await OrdersService.SaveNewRoundAsync(request.IdStola, request.Sala, idRadnika, stavke);
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[HTTP ORDER] Greška pri spremanju narudžbe.", ex);
                return UnknownOrderResult();
            }

            if (!tura.HasValue)
            {
                bool aktivan = await db.Radnici.AnyAsync(x =>
                    x.IdRadnika == idRadnika && x.Aktivan, cancellationToken);

                if (!aktivan)
                    return Results.Unauthorized();

                return Results.Conflict(new { message = "Odabrani sto je zauzeo drugi konobar." });
            }

            string? upozorenje = null;

            try
            {
                await OrdersService.PrintNewRoundAsync(stavke, request.IdStola, sto.Text, radnik.Radnik);
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[HTTP ORDER] Narudžba je spremljena, ali blok nije u potpunosti obrađen.", ex);

                upozorenje = "Narudžba je spremljena, ali blok nije u potpunosti obrađen. Provjerite štampač i kuhinjski ekran.";
            }

            return Results.Ok(new
            {
                success = true,
                saved = true,
                blocksProcessed = upozorenje == null,
                sala = request.Sala,
                idStola = request.IdStola,
                tura = tura.Value,
                konobarId = radnik.IdRadnika,
                konobar = radnik.Radnik,
                message = "Narudžba je spremljena.",
                warning = upozorenje
            });
        }

        // =====================================================
        // PREMJEŠTANJE NARUDŽBE
        // =====================================================

        private async Task<IResult> MoveOrderAsync(MoveOrderRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            try
            {
                var result = await OrdersService.ChangeTableAsync(
                    request.SourceSala ?? "", request.SourceIdStola,
                    request.TargetSala ?? "", request.TargetIdStola,
                    idRadnika, false, cancellationToken: cancellationToken);

                return ToHttpResult(result);
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[HTTP ORDER] Greška pri premještanju narudžbe.", ex);

                return Results.Json(new { message = "Premještanje narudžbe nije potvrđeno. Osvježite stanje stolova." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        // =====================================================
        // SPAJANJE STOLOVA
        // =====================================================

        private async Task<IResult> MergeOrdersAsync(MergeOrderRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            try
            {
                var result = await OrdersService.ChangeTableAsync(
                    request.SourceSala ?? "", request.SourceIdStola,
                    request.TargetSala ?? "", request.TargetIdStola,
                    idRadnika, true, request.TargetWaiterId, request.TargetPin, cancellationToken);

                return ToHttpResult(result);
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[HTTP ORDER] Greška pri spajanju stolova.", ex);

                return Results.Json(new { message = "Spajanje stolova nije potvrđeno. Osvježite stanje stolova." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        // =====================================================
        // PROMJENA KONOBARA
        // =====================================================

        private async Task<IResult> ChangeWaiterAsync(ChangeWaiterRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            try
            {
                var result = await OrdersService.ChangeWaiterAsync(
                    request.Sala ?? "", request.IdStola,
                    idRadnika, request.TargetWaiterId, request.TargetPin, cancellationToken);

                return ToHttpResult(result);
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[HTTP ORDER] Greška pri promjeni konobara.", ex);

                return Results.Json(new { message = "Promjena konobara nije potvrđena. Osvježite stanje stolova." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        // =====================================================
        // HTTP REZULTATI
        // =====================================================

        private static IResult ToHttpResult(OrdersService.OrderChangeResult result)
        {
            int statusCode = result.Status switch
            {
                OrdersService.OrderChangeStatus.Success => StatusCodes.Status200OK,
                OrdersService.OrderChangeStatus.Invalid => StatusCodes.Status400BadRequest,
                OrdersService.OrderChangeStatus.NotFound => StatusCodes.Status404NotFound,
                OrdersService.OrderChangeStatus.Forbidden => StatusCodes.Status403Forbidden,
                OrdersService.OrderChangeStatus.Conflict => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status500InternalServerError
            };

            return Results.Json(new
            {
                success = result.Success,
                message = result.Message
            }, statusCode: statusCode);
        }

        // =====================================================
        // REQUEST MODELI
        // =====================================================

        public sealed record AddOrderRequest(Guid RequestId, string? Sala, int IdStola, OrderItemRequest[]? Stavke);

        public sealed record OrderItemRequest(int IdArtikla, decimal Quantity, string? Note);

        public sealed record MoveOrderRequest(
            string? SourceSala, int SourceIdStola,
            string? TargetSala, int TargetIdStola);

        public sealed record MergeOrderRequest(
            string? SourceSala, int SourceIdStola,
            string? TargetSala, int TargetIdStola,
            int TargetWaiterId, string? TargetPin);

        public sealed record ChangeWaiterRequest(
            string? Sala, int IdStola,
            int TargetWaiterId, string? TargetPin);
    }
}