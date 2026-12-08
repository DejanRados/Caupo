using Caupo.Data;
using Caupo.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.IO;

namespace Caupo.Server
{
    public sealed class ImageGetHandler
    {
        private readonly LoginHandler _loginHandler;

        public ImageGetHandler(LoginHandler loginHandler)
        {
            _loginHandler = loginHandler;
        }

        public void MapEndpoints(WebApplication app)
        {
            app.MapGet("/api/v1/slike/{idArtikla:int}", GetImageAsync);
        }

        private async Task<IResult> GetImageAsync(int idArtikla, HttpContext context, CancellationToken cancellationToken)
        {
            if (!_loginHandler.TryGetWorkerId(context, out _))
                return Results.Unauthorized();

            await using var db = new AppDbContext();

            string? imagePath = await db.Artikli.AsNoTracking()
                .Where(a => a.IdArtikla == idArtikla && a.Aktivan)
                .Select(a => a.Slika)
                .FirstOrDefaultAsync(cancellationToken);

            var image = ResolveImage(imagePath);

            if (image == null)
                return Results.NotFound();

            return Results.File(image.Value.Path, image.Value.ContentType,
                lastModified: new DateTimeOffset(File.GetLastWriteTimeUtc(image.Value.Path)));
        }

        internal static (string Path, string ContentType)? ResolveImage(string? imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath) || imagePath == "bez_slike")
                return null;

            try
            {
                string root = Path.GetFullPath(ArticleImageStorage.ArticlesFolder);
                string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;

                string fullPath = Path.GetFullPath(Path.IsPathRooted(imagePath)
                    ? imagePath : Path.Combine(root, imagePath));

                if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    return null;

                string? contentType = Path.GetExtension(fullPath).ToLowerInvariant() switch
                {
                    ".png" => "image/png",
                    ".jpg" => "image/jpeg",
                    ".jpeg" => "image/jpeg",
                    _ => null
                };

                if (contentType == null || !File.Exists(fullPath))
                    return null;

                return (fullPath, contentType);
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (NotSupportedException)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
        }
    }
}