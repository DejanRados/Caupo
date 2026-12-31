using Caupo.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Security.Cryptography;

namespace Caupo.Server
{
    public sealed class LoginHandler
    {
        private readonly IMemoryCache _sessions;

        public LoginHandler(IMemoryCache sessions)
        {
            _sessions = sessions;
        }

        public void MapEndpoints(WebApplication app)
        {
            app.MapPost("/api/v1/login", LoginAsync).RequireRateLimiting("login");
            app.MapPost("/api/v1/logout", Logout);
            app.MapGet("/api/v1/me", MeAsync);
        }

        private async Task<IResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.Pin))
                return Results.BadRequest(new { message = "Unesite lozinku." });

            await using var db = new AppDbContext();

            var radnik = await db.Radnici.AsNoTracking()
                .Where(r => r.Aktivan && r.Lozinka == request.Pin)
                .Select(r => new { r.IdRadnika, r.Radnik, r.Dozvole })
                .FirstOrDefaultAsync(cancellationToken);

            if (radnik == null)
                return Results.Json(new { message = "Pogrešna lozinka." }, statusCode: 401);

            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

            _sessions.Set($"session:{token}", radnik.IdRadnika, TimeSpan.FromHours(12));

            return Results.Ok(new { token, radnik.IdRadnika, radnik.Radnik, radnik.Dozvole });
        }

        private IResult Logout(HttpContext context)
        {
            string? token = GetToken(context);

            if (token == null || !TryGetWorkerId(token, out _))
                return Results.Unauthorized();

            _sessions.Remove($"session:{token}");

            return Results.Ok(new { message = "Uspješno ste odjavljeni." });
        }

        private async Task<IResult> MeAsync(HttpContext context, CancellationToken cancellationToken)
        {
            if (!TryGetWorkerId(context, out int idRadnika))
                return Results.Unauthorized();

            await using var db = new AppDbContext();

            var radnik = await db.Radnici.AsNoTracking()
                .Where(r => r.Aktivan && r.IdRadnika == idRadnika)
                .Select(r => new { r.IdRadnika, r.Radnik, r.Dozvole })
                .FirstOrDefaultAsync(cancellationToken);

            return radnik == null ? Results.Unauthorized() : Results.Ok(radnik);
        }

        public bool TryGetWorkerId(HttpContext context, out int idRadnika)
        {
            return TryGetWorkerId(GetToken(context), out idRadnika);
        }

        internal bool TryGetWorkerId(string? token, out int idRadnika)
        {
            idRadnika = 0;

            if (token?.Length != 64)
                return false;

            string key = $"session:{token}";

            if (!_sessions.TryGetValue<int>(key, out int workerId))
                return false;

            using var db = new AppDbContext();

            bool aktivan = db.Radnici.AsNoTracking()
                .Any(x => x.IdRadnika == workerId && x.Aktivan);

            if (!aktivan)
            {
                _sessions.Remove(key);
                return false;
            }

            idRadnika = workerId;
            return true;
        }

        internal static string? GetToken(HttpContext context)
        {
            string authorization = context.Request.Headers.Authorization.ToString();

            if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return null;

            string token = authorization[7..].Trim();

            return token.Length == 64 ? token : null;
        }

        public sealed record LoginRequest(string? Pin);
    }
}