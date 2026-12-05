using Caupo.Data;
using Caupo.Fiscal.Common;
using Caupo.Fiscal.Croatia;
using Caupo.Fiscal.Federation;
using Caupo.Fiscal.RS;
using Caupo.Fiscal.Serbia;
using Caupo.Licensing;
using Microsoft.EntityFrameworkCore;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Fiscal
{
    public static class FiscalServiceFactory
    {
        private const int TrialDailyReceiptLimit = 5;
        private const int TrialReceiptItemLimit = 3;

        public static IFiscalService Create(string? country)
        {
            using var manager = new LicenseManager();
            LicenseState state = manager.EvaluateLocal();

            if (!state.CanOperate)
                throw new FiscalException(state.Message);

            string value = country?.Trim() ?? string.Empty;

            IFiscalService service = value switch
            {
                "FederacijaBiH" => new FederationFiscalService(),
                "RepublikaSrpska" => new RsFiscalService(),
                "Hrvatska" => new CroatiaFiscalService(),
                "Srbija" => new SerbiaFiscalService(),
                _ => throw new FiscalException($"Nepoznata ili nepodešena država: '{value}'.")
            };

            return state.IsTrial ? new TrialFiscalService(service) : service;
        }

        private sealed class TrialFiscalService : IFiscalService
        {
            private readonly IFiscalService _service;
            private static readonly SemaphoreSlim Sync = new(1, 1);

            public TrialFiscalService(IFiscalService service)
            {
                _service = service;
            }

            public async Task<FiscalResult> IzdajRacunAsync(FiscalRequest request, CancellationToken cancellationToken = default)
            {
                await Sync.WaitAsync(cancellationToken);

                try
                {
                    using var manager = new LicenseManager();
                    LicenseState state = manager.EvaluateLocal();

                    if (!state.CanOperate)
                        return FiscalResult.Failed(state.Message);

                    if (state.IsTrial && !request.IsRefund)
                    {
                        if (request.Items.Count > TrialReceiptItemLimit)
                            return FiscalResult.Failed($"Probna verzija Caupa dozvoljava najviše {TrialReceiptItemLimit} stavke po računu.");

                        DateTime today = DateTime.Today;
                        DateTime tomorrow = today.AddDays(1);

                        await using var db = new AppDbContext();

                        int receiptCount = await db.Set<TblRacuni>()
                            .AsNoTracking()
                            .CountAsync(x => x.Datum >= today && x.Datum < tomorrow, cancellationToken);

                        if (receiptCount >= TrialDailyReceiptLimit)
                            return FiscalResult.Failed($"Dostigli ste dnevno ograničenje od {TrialDailyReceiptLimit} računa u probnoj verziji Caupa.\n\nKupite licencu za neograničeno izdavanje računa.");
                    }

                    return await _service.IzdajRacunAsync(request, cancellationToken);
                }
                finally
                {
                    Sync.Release();
                }
            }
        }
    }
}