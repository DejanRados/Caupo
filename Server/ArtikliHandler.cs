using Caupo.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Caupo.Server
{
    public sealed class ArtikliHandler
    {
        private readonly LoginHandler _loginHandler;

        public ArtikliHandler(LoginHandler loginHandler)
        {
            _loginHandler = loginHandler;
        }

        public void MapEndpoints(WebApplication app)
        {
            app.MapGet("/api/v1/artikli", GetArtikliAsync);
            app.MapGet("/api/v1/kategorije", GetKategorijeAsync);
        }

        private async Task<IResult> GetArtikliAsync(HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            await using var db = new AppDbContext();

            var artikli = await db.Artikli.AsNoTracking()
                .Where(a => a.Aktivan)
                .OrderBy(a => a.VrstaArtikla)
                .ThenBy(a => a.Pozicija)
                .Select(a => new
                {
                    a.IdArtikla,
                    a.Sifra,
                    a.InternaSifra,
                    a.Artikl,
                    a.Cijena,
                    a.JedinicaMjere,
                    a.PoreskaStopa,
                    a.PorezNaPotrosnju,
                    a.VrstaArtikla,
                    a.Kategorija,
                    a.Pozicija,
                    a.Koktel,
                    a.Normativ,
                    a.ArtiklNormativ,
                    a.Aktivan,
                    a.Slika
                })
                .ToListAsync(cancellationToken);

            var response = artikli.Select(a => new
            {
                a.IdArtikla,
                a.Sifra,
                a.InternaSifra,
                a.Artikl,
                a.Cijena,
                a.JedinicaMjere,
                a.PoreskaStopa,
                a.PorezNaPotrosnju,
                a.VrstaArtikla,
                a.Kategorija,
                a.Pozicija,
                a.Koktel,
                a.Normativ,
                a.ArtiklNormativ,
                a.Aktivan,
                Slika = string.IsNullOrWhiteSpace(a.Slika) || a.Slika == "bez_slike"
                    ? null : $"/api/v1/slike/{a.IdArtikla}"
            });

            return Results.Ok(response);
        }

        private async Task<IResult> GetKategorijeAsync(HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            await using var db = new AppDbContext();

            var kategorije = await db.Kategorije.AsNoTracking()
                .OrderBy(k => k.VrstaArtikla)
                .ThenBy(k => k.IdKategorije)
                .Select(k => new
                {
                    k.IdKategorije,
                    k.Kategorija,
                    k.VrstaArtikla
                })
                .ToListAsync(cancellationToken);

            return Results.Ok(kategorije);
        }
    }
}