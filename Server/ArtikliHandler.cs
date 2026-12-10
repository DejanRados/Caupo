using Caupo.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Caupo.Server
{
    public sealed class ArtikliHandler
    {
        private readonly LoginHandler _loginHandler;
        private static readonly JsonSerializerOptions CatalogJsonOptions = new(JsonSerializerDefaults.Web);

        public ArtikliHandler(LoginHandler loginHandler)
        {
            _loginHandler = loginHandler;
        }

        public void MapEndpoints(WebApplication app)
        {
            app.MapPost("/api/v1/artikli", SyncArtikliAsync);
            app.MapGet("/api/v1/kategorije", GetKategorijeAsync);
        }

        // =====================================================
        // SINHRONIZACIJA KATALOGA
        // =====================================================

        private async Task<IResult> SyncArtikliAsync(CatalogSyncRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            var catalog = await ReadCatalogAsync(null, cancellationToken);
            string version = GetCatalogVersion(catalog);

            if (string.Equals(request.Version, version, StringComparison.Ordinal))
                return Results.Ok(new CatalogSyncResponse(version, false, new(), Array.Empty<int>()));

            if (request.Version == null && request.Versions == null)
                return Results.Ok(new CatalogSyncResponse(version, false, catalog, Array.Empty<int>()));

            if (request.Versions == null)
                return Results.Ok(new CatalogSyncResponse(version, true, new(), Array.Empty<int>()));

            var updated = catalog
                .Where(x => !request.Versions.TryGetValue(x.Key, out string? localVersion) ||
                    !string.Equals(x.Value.Version, localVersion, StringComparison.Ordinal))
                .ToDictionary(x => x.Key, x => x.Value);

            int[] deleted = request.Versions.Keys.Where(id => !catalog.ContainsKey(id)).ToArray();

            return Results.Ok(new CatalogSyncResponse(version, false, updated, deleted));
        }

        // =====================================================
        // PROMJENE ZA SIGNALR
        // =====================================================

        internal static async Task<CatalogChanges> ReadChangesAsync(int[] articleIds, CancellationToken cancellationToken = default)
        {
            var updated = await ReadCatalogAsync(articleIds, cancellationToken);
            int[] deleted = articleIds.Where(id => !updated.ContainsKey(id)).ToArray();

            return new CatalogChanges(updated, deleted);
        }

        // =====================================================
        // UCITAVANJE ARTIKALA
        // =====================================================

        private static async Task<Dictionary<int, CatalogArticle>> ReadCatalogAsync(int[]? articleIds, CancellationToken cancellationToken)
        {
            await using var db = new AppDbContext();

            var query = db.Artikli.AsNoTracking().Where(a => a.Aktivan);

            if (articleIds != null)
                query = query.Where(a => articleIds.Contains(a.IdArtikla));

            var artikli = await query
                .OrderBy(a => a.IdArtikla)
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

            var imageVersions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var catalog = new Dictionary<int, CatalogArticle>(artikli.Count);

            string? ResolveVersion(string? imagePath)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(imagePath) || imagePath == "bez_slike")
                    return null;

                if (imageVersions.TryGetValue(imagePath, out string? version))
                    return version;

                var image = ImageGetHandler.ResolveImage(imagePath);
                version = image.HasValue ? GetImageVersion(image.Value.Path) : null;

                imageVersions[imagePath] = version;
                return version;
            }

            foreach (var a in artikli)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string? imageVersion = ResolveVersion(a.Slika);

                var article = new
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
                    Slika = imageVersion == null ? null : $"/api/v1/slike/{a.IdArtikla}",
                    SlikaVerzija = imageVersion
                };

                JsonElement data = JsonSerializer.SerializeToElement(article, CatalogJsonOptions);

                catalog.Add(a.IdArtikla, new CatalogArticle(GetArticleVersion(data), data));
            }

            return catalog;
        }

        // =====================================================
        // VERZIJE ARTIKALA I KATALOGA
        // =====================================================

        private static string GetArticleVersion(JsonElement article)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

            foreach (var property in article.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                var value = property.Value;

                writer.Write(property.Name);
                writer.Write((byte)value.ValueKind);

                switch (value.ValueKind)
                {
                    case JsonValueKind.String:
                        writer.Write(value.GetString()!);
                        break;

                    case JsonValueKind.Number:
                        writer.Write(value.GetDecimal().ToString("G29", CultureInfo.InvariantCulture));
                        break;

                    case JsonValueKind.True:
                    case JsonValueKind.False:
                    case JsonValueKind.Null:
                        break;

                    default:
                        throw new InvalidDataException($"Nepodržan tip svojstva artikla: {property.Name}.");
                }
            }

            writer.Flush();

            return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
        }

        private static string GetCatalogVersion(Dictionary<int, CatalogArticle> catalog)
        {
            string identity = string.Concat(catalog.OrderBy(x => x.Key).Select(x => x.Value.Version));

            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        }

        // =====================================================
        // KATEGORIJE
        // =====================================================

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

        // =====================================================
        // VERZIJA SLIKE
        // =====================================================

        internal static string? GetImageVersion(string path)
        {
            try
            {
                var file = new FileInfo(path);

                if (!file.Exists || file.Length == 0)
                    return null;

                string identity = FormattableString.Invariant(
                    $"{file.FullName.ToUpperInvariant()}|{file.Length}|{file.CreationTimeUtc.Ticks}|{file.LastWriteTimeUtc.Ticks}");

                return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        // =====================================================
        // API MODELI
        // =====================================================

        public sealed record CatalogArticle(string Version, JsonElement Article);

        public sealed record CatalogSyncRequest(string? Version, Dictionary<int, string>? Versions);

        public sealed record CatalogSyncResponse(string Version, bool NeedsVersions,
            Dictionary<int, CatalogArticle> Updated, int[] Deleted);

        internal sealed record CatalogChanges(Dictionary<int, CatalogArticle> Updated, int[] Deleted);
    }
}