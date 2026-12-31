using Caupo.Data;
using Caupo.Properties;
using Microsoft.EntityFrameworkCore;
using System.IO;
using System.Text.Json;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Services
{
    public static class TaxRatesJsonService
    {
        public sealed class TaxRatesFile
        {
            public int Version { get; set; }
            public string Updated { get; set; } = string.Empty;
            public Dictionary<string, CountryTaxRates> Countries { get; set; } = new();
        }

        public sealed class CountryTaxRates
        {
            public List<TaxRate> Rates { get; set; } = new();
        }

        public sealed class TaxRate
        {
            public string Opis { get; set; } = string.Empty;
            public decimal Postotak { get; set; }
            public string Oznaka { get; set; } = string.Empty;
        }

        public static string GetConfigurationKey(string country, string? serbiaEnvironment = null)
        {
            country = country.Trim();

            if (!string.Equals(country, "Srbija", StringComparison.OrdinalIgnoreCase))
                return country;

            string environment = (serbiaEnvironment ?? Settings.Default.SrbijaEnvironment)?.Trim() ?? string.Empty;

            bool production = string.Equals(environment, "Produkcija", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase);

            return production ? "Srbija" : "SrbijaSandbox";
        }

        public static async Task<TaxRatesFile> LoadAsync()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "poreskestope.json");

            if (!File.Exists(path))
                throw new FileNotFoundException("Datoteka poreskih stopa nije pronađena.", path);

            string json = await File.ReadAllTextAsync(path);

            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            };

            var data = JsonSerializer.Deserialize<TaxRatesFile>(json, options);

            if (data == null || data.Version <= 0)
                throw new InvalidOperationException("Datoteka poreskih stopa nije ispravna.");

            return data;
        }

        public static async Task<IReadOnlyList<TaxRate>> GetRatesAsync(string country, string? serbiaEnvironment = null)
        {
            var data = await LoadAsync();
            string configurationKey = GetConfigurationKey(country, serbiaEnvironment);

            if (!data.Countries.TryGetValue(configurationKey, out var countryRates) || countryRates.Rates.Count == 0)
                throw new InvalidOperationException($"Poreske stope za konfiguraciju '{configurationKey}' nisu pronađene.");

            return countryRates.Rates;
        }

        public static async Task<bool> SynchronizeAsync(string country, bool fromSettings = false, string? serbiaEnvironment = null)
        {
            if (!CashRegisterConfigurationService.IsMainCashRegister)
                return false;

            var data = await LoadAsync();
            string configurationKey = GetConfigurationKey(country, serbiaEnvironment);

            if (!data.Countries.TryGetValue(configurationKey, out var countryRates) || countryRates.Rates.Count == 0)
                throw new InvalidOperationException($"Poreske stope za konfiguraciju '{configurationKey}' nisu pronađene.");

            string savedConfigurationKey = GetConfigurationKey(
                Settings.Default.Country ?? string.Empty, Settings.Default.SrbijaEnvironment);

            bool configurationChanged = fromSettings &&
                !string.Equals(savedConfigurationKey, configurationKey, StringComparison.OrdinalIgnoreCase);

            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync();

            int trenutnaVerzija = await ReadVersionAsync(db);

            if (data.Version <= trenutnaVerzija && !configurationChanged)
            {
                bool potrebnoUskladjivanje = false;

                if (fromSettings && data.Version == trenutnaVerzija)
                {
                    var aktivneStope = await db.PoreskeStope.AsNoTracking()
                        .Where(x => x.Aktivna)
                        .ToListAsync();

                    if (aktivneStope.Count == 0)
                    {
                        potrebnoUskladjivanje = true;
                    }
                    else if (country != "Srbija")
                    {
                        potrebnoUskladjivanje =
                            aktivneStope.Count != countryRates.Rates.Count ||
                            countryRates.Rates.Any(nova =>
                                !aktivneStope.Any(stopa =>
                                    string.Equals(stopa.Oznaka?.Trim(), nova.Oznaka.Trim(), StringComparison.Ordinal) &&
                                    stopa.Postotak == nova.Postotak));
                    }
                }

                if (!potrebnoUskladjivanje)
                {
                    await transaction.CommitAsync();
                    return false;
                }
            }

            // Jednokratno usklađivanje starih RS oznaka.
            if (trenutnaVerzija == 0 && country == "RepublikaSrpska")
            {
                await db.Database.ExecuteSqlRawAsync("""
                    UPDATE tblPoreskeStope
                    SET Oznaka = CASE TRIM(Oznaka)
                        WHEN 'A' THEN 'А'
                        WHEN 'E' THEN 'Е'
                        WHEN 'J' THEN 'Ј'
                        WHEN 'K' THEN 'К'
                    END
                    WHERE TRIM(Oznaka) IN ('A', 'E', 'J', 'K')
                    """);
            }

            await ApplyRatesAsync(db, countryRates.Rates);
            await WriteVersionAsync(db, data.Version);

            await transaction.CommitAsync();

            return true;
        }

        public static async Task SavePfrRatesAsync(IReadOnlyCollection<TblPoreskeStope> stope)
        {
            var data = await LoadAsync();

            var noveStope = stope.Select(x => new TaxRate
            {
                Oznaka = x.Oznaka ?? string.Empty,
                Opis = x.Opis ?? string.Empty,
                Postotak = x.Postotak ?? throw new InvalidOperationException("PFR je vratio nedefinisan postotak.")
            }).ToList();

            await using var db = new AppDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync();

            await ReadVersionAsync(db);
            await ApplyRatesAsync(db, noveStope);
            await WriteVersionAsync(db, data.Version);

            await transaction.CommitAsync();
        }

        private static async Task ApplyRatesAsync(AppDbContext db, IReadOnlyCollection<TaxRate> noveStope)
        {
            if (noveStope.Count == 0)
                throw new InvalidOperationException("Nema poreskih stopa za spremanje.");

            if (noveStope.Any(x => string.IsNullOrWhiteSpace(x.Oznaka) || x.Postotak < 0m))
                throw new InvalidOperationException("Poreske stope nisu ispravno definisane.");

            if (noveStope.Select(x => x.Oznaka.Trim()).Distinct(StringComparer.Ordinal).Count() != noveStope.Count)
                throw new InvalidOperationException("Postoje duplirane poreske oznake.");

            var postojeceStope = await db.PoreskeStope.ToListAsync();

            var aktivneStope = new Dictionary<string, TblPoreskeStope>(StringComparer.Ordinal);

            foreach (var nova in noveStope)
            {
                string oznaka = nova.Oznaka.Trim();

                var stopa = postojeceStope
                    .Where(x => x.Aktivna &&
                                x.Oznaka == oznaka &&
                                x.Postotak == nova.Postotak)
                    .OrderByDescending(x => x.IdStope)
                    .FirstOrDefault();

                if (stopa == null)
                {
                    stopa = new TblPoreskeStope
                    {
                        Oznaka = oznaka,
                        Postotak = nova.Postotak,
                        Opis = nova.Opis.Trim(),
                        Aktivna = true
                    };

                    db.PoreskeStope.Add(stopa);
                }
                else
                {
                    stopa.Opis = nova.Opis.Trim();
                }

                aktivneStope.Add(oznaka, stopa);
            }

            foreach (var stopa in postojeceStope)
                stopa.Aktivna = false;

            foreach (var stopa in aktivneStope.Values)
                stopa.Aktivna = true;

            await db.SaveChangesAsync();

            foreach (var stopa in aktivneStope.Values)
            {
                var stariId = postojeceStope
                    .Where(x => x.Oznaka == stopa.Oznaka && x.IdStope != stopa.IdStope)
                    .Select(x => x.IdStope)
                    .ToList();

                if (stariId.Count == 0)
                    continue;

                await db.Artikli
                    .Where(x => x.PoreskaStopa.HasValue && stariId.Contains(x.PoreskaStopa.Value))
                    .ExecuteUpdateAsync(x => x.SetProperty(a => a.PoreskaStopa, (int?)stopa.IdStope));
            }
        }

        private static async Task<int> ReadVersionAsync(AppDbContext db)
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS tblPoreskeStopeVerzija
                (
                    Id INTEGER PRIMARY KEY CHECK (Id = 1),
                    Verzija INTEGER NOT NULL
                )
                """);

            return await db.Database.SqlQueryRaw<int>(
                "SELECT COALESCE(MAX(Verzija), 0) AS Value FROM tblPoreskeStopeVerzija")
                .SingleAsync();
        }

        private static async Task WriteVersionAsync(AppDbContext db, int verzija)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tblPoreskeStopeVerzija (Id, Verzija)
                VALUES (1, {verzija})
                ON CONFLICT(Id) DO UPDATE SET Verzija = excluded.Verzija
                WHERE excluded.Verzija > tblPoreskeStopeVerzija.Verzija
                """);
        }
    }
}