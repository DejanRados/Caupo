using Caupo.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.IO;

namespace Caupo.Server
{
    public sealed class ImagesBatchHandler
    {
        private readonly LoginHandler _loginHandler;

        public ImagesBatchHandler(LoginHandler loginHandler)
        {
            _loginHandler = loginHandler;
        }

        public void MapEndpoints(WebApplication app)
        {
            app.MapPost("/api/v1/slike/batch", GetImagesAsync);
        }

        private async Task<IResult> GetImagesAsync(ImageBatchRequest request, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            if (request.IdArtikala == null || request.IdArtikala.Length == 0)
                return Results.Ok(new ImageBatchResponse());

            if (request.IdArtikala.Length > 50)
                return Results.BadRequest(new { message = "Najviše 50 artikala po zahtjevu." });

            int[] ids = request.IdArtikala.Where(id => id > 0).Distinct().ToArray();

            await using var db = new AppDbContext();

            var artikli = await db.Artikli.AsNoTracking()
                .Where(a => a.Aktivan && ids.Contains(a.IdArtikla))
                .Select(a => new { a.IdArtikla, a.Slika })
                .ToListAsync(cancellationToken);

            var response = new ImageBatchResponse();

            foreach (var artikl in artikli)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var image = ImageGetHandler.ResolveImage(artikl.Slika);

                if (image == null)
                    continue;

                string? version = ArtikliHandler.GetImageVersion(image.Value.Path);

                if (version == null)
                    continue;

                byte[] bytes;

                try
                {
                    bytes = await File.ReadAllBytesAsync(image.Value.Path, cancellationToken);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                if (bytes.Length == 0 || version != ArtikliHandler.GetImageVersion(image.Value.Path))
                    continue;

                response.Images.Add(new ImageBatchItem
                {
                    IdArtikla = artikl.IdArtikla,
                    Filename = Path.GetFileName(image.Value.Path),
                    ContentType = image.Value.ContentType,
                    SlikaVerzija = version,
                    Base64 = Convert.ToBase64String(bytes)
                });
            }

            return Results.Ok(response);
        }

        public sealed record ImageBatchRequest(int[]? IdArtikala);

        public sealed class ImageBatchItem
        {
            public int IdArtikla { get; set; }
            public string Filename { get; set; } = string.Empty;
            public string ContentType { get; set; } = string.Empty;
            public string SlikaVerzija { get; set; } = string.Empty;
            public string Base64 { get; set; } = string.Empty;
        }

        public sealed class ImageBatchResponse
        {
            public bool Success { get; set; } = true;
            public List<ImageBatchItem> Images { get; set; } = new();
        }
    }
}