using Caupo.Data;
using Caupo.Models;
using Caupo.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Caupo.Server
{
    public sealed class BlokHandler
    {
        private readonly LoginHandler _loginHandler;

        public BlokHandler(LoginHandler loginHandler)
        {
            _loginHandler = loginHandler;
        }

        public void MapEndpoints(WebApplication app)
        {
            app.MapPost("/api/v1/blokovi", PrintBlocksAsync);
            app.MapPost("/api/v1/blokovi/ponovi", ReprintBlockAsync);
        }

        // =====================================================
        // SAMOSTALNO ŠTAMPANJE BLOKOVA
        // =====================================================

        private async Task<IResult> PrintBlocksAsync(PrintBlocksRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            if (request.Stavke == null || request.Stavke.Length == 0)
                return Results.BadRequest(new { message = "Nema stavki za štampanje bloka." });

            if (request.Stavke.Any(x => x == null || x.IdArtikla <= 0 || x.Quantity <= 0m))
                return Results.BadRequest(new { message = "Blok sadrži neispravnu stavku ili količinu." });

            await using var db = new AppDbContext();

            var radnik = await db.Radnici.AsNoTracking()
                .Where(x => x.IdRadnika == idRadnika)
                .Select(x => new { x.Radnik })
                .FirstOrDefaultAsync(cancellationToken);

            if (radnik == null)
                return Results.Unauthorized();

            int[] ids = request.Stavke.Select(x => x.IdArtikla).Distinct().ToArray();

            var artikli = await db.Artikli.AsNoTracking()
                .Where(x => x.Aktivan && ids.Contains(x.IdArtikla))
                .ToDictionaryAsync(x => x.IdArtikla, cancellationToken);

            var stavke = new List<RacunStavka>();

            foreach (var item in request.Stavke)
            {
                if (!artikli.TryGetValue(item.IdArtikla, out var artikl))
                    return Results.BadRequest(new { message = "Jedan od artikala više nije dostupan." });

                if (!artikl.Cijena.HasValue)
                    return Results.BadRequest(new { message = $"Artikl '{artikl.Artikl}' nema definisanu cijenu." });

                stavke.Add(new RacunStavka
                {
                    ArtiklId = artikl.IdArtikla,
                    Name = artikl.Artikl,
                    Sifra = artikl.Sifra,
                    Naziv = artikl.ArtiklNormativ,
                    UnitPrice = artikl.Cijena,
                    Quantity = item.Quantity,
                    Proizvod = artikl.VrstaArtikla,
                    JedinicaMjere = artikl.JedinicaMjere,
                    PoreskaStopa = artikl.PoreskaStopa,
                    PorezNaPotrosnju = artikl.PorezNaPotrosnju,
                    Koktel = artikl.Koktel,
                    Note = item.Note
                });
            }

            var kuhinjaStavke = stavke.Where(x => x.Proizvod == 1).ToList();
            var sankStavke = stavke.Where(x => x.Proizvod == 0).ToList();

            if (kuhinjaStavke.Count == 0 && sankStavke.Count == 0)
                return Results.BadRequest(new { message = "Nema artikala za šank ili kuhinju." });

            var warnings = new List<string>();

            bool kuhinjaProcessed = false;
            bool sankProcessed = false;

            cancellationToken.ThrowIfCancellationRequested();

            if (kuhinjaStavke.Count > 0)
            {
                try
                {
                    var printer = new BlokPrinter(kuhinjaStavke, "Kuhinja", "Kasa", "Kasa", radnik.Radnik);
                    await printer.Print();

                    kuhinjaProcessed = true;
                }
                catch (Exception ex)
                {
                    AuditLogService.WriteTechnical("[HTTP BLOK] Greška pri obradi kuhinjskog bloka.", ex);
                    warnings.Add("Kuhinjski blok nije u potpunosti obrađen.");
                }
            }

            if (sankStavke.Count > 0)
            {
                try
                {
                    bool printerConfigured = !string.IsNullOrWhiteSpace(Properties.Settings.Default.SankPrinter);

                    var printer = new BlokPrinter(sankStavke, "Sank", "Kasa", "Kasa", radnik.Radnik);
                    await printer.Print();

                    if (printerConfigured)
                    {
                        sankProcessed = true;
                    }
                    else
                    {
                        warnings.Add("Šank blok je spremljen, ali štampač za šank nije podešen.");
                    }
                }
                catch (Exception ex)
                {
                    AuditLogService.WriteTechnical("[HTTP BLOK] Greška pri obradi bloka za šank.", ex);
                    warnings.Add("Blok za šank nije u potpunosti obrađen.");
                }
            }

            return Results.Ok(new
            {
                success = warnings.Count == 0,
                kuhinjaProcessed,
                sankProcessed,
                message = warnings.Count == 0
                    ? "Obrada blokova je završena."
                    : "Provjerite štampače i kuhinjski ekran.",
                warning = warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings)
            });
        }

        // =====================================================
        // PONOVNI ISPIS BLOKA
        // =====================================================

        private async Task<IResult> ReprintBlockAsync(ReprintBlockRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            if (string.IsNullOrWhiteSpace(request.Sala))
                return Results.BadRequest(new { message = "Nije odabrana sala." });

            if (!OrdersService.TableExists(request.Sala, request.IdStola))
                return Results.NotFound(new { message = "Odabrani sto ne postoji." });

            if (request.Proizvod != 0 && request.Proizvod != 1)
                return Results.BadRequest(new { message = "Odaberite blok za šank ili kuhinju." });

            var narudzba = await OrdersService.LoadOrderAsync(request.Sala, request.IdStola, cancellationToken);

            if (narudzba.Count == 0)
                return Results.NotFound(new { message = "Sto nema otvorenu narudžbu." });

            if (OrdersService.BelongsToOtherWaiter(narudzba, idRadnika))
                return Results.Json(new { message = "Narudžba ne pripada Vama." },
                    statusCode: StatusCodes.Status403Forbidden);

            await using var db = new AppDbContext();

            string sto = request.IdStola.ToString();

            try
            {
                int brojBloka;

                if (request.Proizvod == 0)
                {
                    var blok = await db.Sank.AsNoTracking()
                        .Where(x => x.Sto == sto)
                        .OrderByDescending(x => x.IdSanka)
                        .FirstOrDefaultAsync(cancellationToken);

                    if (blok == null)
                        return Results.NotFound(new { message = "Za ovaj sto ne postoji blok za šank." });

                    var stavke = await db.SankStavke.AsNoTracking()
                        .Where(x => x.IdSanka == blok.IdSanka)
                        .OrderBy(x => x.IdStavke)
                        .ToListAsync(cancellationToken);

                    if (stavke.Count == 0)
                        return Results.NotFound(new { message = "Blok za šank nema spremljenih stavki." });

                    cancellationToken.ThrowIfCancellationRequested();

                    var printer = BlokPrinter.FromSankBlock(blok, stavke);
                    printer.Reprint();

                    brojBloka = blok.IdSanka;
                }
                else
                {
                    var blok = await db.Kuhinja.AsNoTracking()
                        .Where(x => x.Sto == sto)
                        .OrderByDescending(x => x.IdKuhinje)
                        .FirstOrDefaultAsync(cancellationToken);

                    if (blok == null)
                        return Results.NotFound(new { message = "Za ovaj sto ne postoji blok za kuhinju." });

                    var stavke = await db.KuhinjaStavke.AsNoTracking()
                        .Where(x => x.IdKuhinje == blok.IdKuhinje)
                        .OrderBy(x => x.IdStavke)
                        .ToListAsync(cancellationToken);

                    if (stavke.Count == 0)
                        return Results.NotFound(new { message = "Kuhinjski blok nema spremljenih stavki." });

                    cancellationToken.ThrowIfCancellationRequested();

                    var printer = BlokPrinter.FromKuhinjaBlock(blok, stavke);
                    printer.Reprint();

                    brojBloka = blok.IdKuhinje;
                }

                return Results.Ok(new
                {
                    success = true,
                    brojBloka,
                    proizvod = request.Proizvod,
                    message = $"BLOK {brojBloka} ponovo je poslat na štampanje."
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AuditLogService.WriteTechnical("[HTTP BLOK] Greška pri ponovnom ispisu bloka.", ex);

                return Results.Ok(new
                {
                    success = false,
                    message = "Blok nije moguće ponovo isprintati. Provjerite štampač."
                });
            }
        }

        // =====================================================
        // REQUEST MODELI
        // =====================================================

        public sealed record PrintBlocksRequest(OrdersHandler.OrderItemRequest[]? Stavke);

        public sealed record ReprintBlockRequest(string? Sala, int IdStola, int Proizvod);
    }
}