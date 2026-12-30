using Caupo.Data;
using Caupo.Fiscal;
using Caupo.Fiscal.Common;
using Caupo.Fiscal.Croatia;
using Caupo.Fiscal.Croatia.Helpers;
using Caupo.Fiscal.Croatia.Models;
using Caupo.Fiscal.Federation;
using Caupo.Fiscal.Federation.Models;
using Caupo.Fiscal.RepublikaSrpska.Helpers;
using Caupo.Fiscal.RS;
using Caupo.Fiscal.RS.Models;
using Caupo.Fiscal.Serbia;
using Caupo.Fiscal.Serbia.Models;
using Caupo.Models;
using Caupo.Services;
using Caupo.Views;
using Microsoft.EntityFrameworkCore;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using System.Runtime.CompilerServices;
using System.Windows;
using SearchSuggestion = Caupo.UserControls.SearchSuggestion;
using static Caupo.Data.DatabaseTables;

namespace Caupo.ViewModels
{
    public class ReceiptsViewModel : INotifyPropertyChanged
    {
        // ============================================================
        // RAČUNI
        // ============================================================

        public ObservableCollection<TblRacuni> Receipts { get; } = new();
        public ObservableCollection<TblRacunStavka> ReceiptItems { get; } = new();

        private ObservableCollection<RacunStavka> _stavkeRacuna = new();

        public ObservableCollection<RacunStavka> StavkeRacuna
        {
            get => _stavkeRacuna;
            set
            {
                _stavkeRacuna = value;
                OnPropertyChanged();
            }
        }

        // ============================================================
        // ODABRANI RAČUN
        // ============================================================

        private TblRacuni? _selectedReceipt;

        public TblRacuni? SelectedReceipt
        {
            get => _selectedReceipt;
            set
            {
                if (_selectedReceipt == value)
                    return;

                _selectedReceipt = value;

                OnPropertyChanged();
                OnPropertyChanged(nameof(CanReprint));
                OnPropertyChanged(nameof(CanIssueCopy));
                OnPropertyChanged(nameof(CanRefund));
                OnPropertyChanged(nameof(CanFiscalizeLater));
                OnPropertyChanged(nameof(CanMarkImpossible));
            }
        }

        // ============================================================
        // DRŽAVA / NAČIN ŠTAMPE
        // ============================================================

        private string Country => Properties.Settings.Default.Country ?? string.Empty;

        private bool IsCroatia => string.Equals(Country, "Hrvatska", StringComparison.OrdinalIgnoreCase);
        private bool IsSerbia => string.Equals(Country, "Srbija", StringComparison.OrdinalIgnoreCase);
        private bool IsRs => string.Equals(Country, "RepublikaSrpska", StringComparison.OrdinalIgnoreCase);
        private bool IsFederation => string.Equals(Country, "FederacijaBiH", StringComparison.OrdinalIgnoreCase);

        private bool UsesExternalPrinter =>
            string.Equals(Properties.Settings.Default.ExterniPrinter, "DA", StringComparison.OrdinalIgnoreCase);

        private bool IsFiscalized =>
            string.Equals(SelectedReceipt?.Fiskalizovan, "DA", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(SelectedReceipt?.Fiskalizovan, FiscalizationStatus.Fiscalized.ToString(), StringComparison.OrdinalIgnoreCase);

        private bool IsRefunded =>
            string.Equals(SelectedReceipt?.Reklamiran, "DA", StringComparison.OrdinalIgnoreCase);

        // ============================================================
        // DOZVOLJENE OPERACIJE
        // ============================================================

        public bool CanReprint =>  IsCroatia && SelectedReceipt != null && IsFiscalized;

        public bool CanIssueCopy
        {
            get
            {
                if (SelectedReceipt == null || !IsFiscalized)
                    return false;

                return IsSerbia || IsRs || IsFederation;
            }
        }

        public bool CanRefund
        {
            get
            {
                if (SelectedReceipt == null || !IsFiscalized || IsRefunded)
                    return false;

                if (IsCroatia && string.Equals(SelectedReceipt.TipRacuna, "Storno", StringComparison.OrdinalIgnoreCase))
                    return false;

                return true;
            }
        }

        public bool CanFiscalizeLater
        {
            get
            {
                if (SelectedReceipt == null)
                    return false;

                return IsCroatia &&
                       string.Equals(
                           SelectedReceipt.Fiskalizovan,
                           FiscalizationStatus.NotFiscalized.ToString(),
                           StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool CanMarkImpossible
        {
            get
            {
                if (SelectedReceipt == null)
                    return false;

                return IsCroatia &&
                       string.Equals(
                           SelectedReceipt.Fiskalizovan,
                           FiscalizationStatus.NotFiscalized.ToString(),
                           StringComparison.OrdinalIgnoreCase);
            }
        }

        // ============================================================
        // FILTER
        // ============================================================

        private ObservableCollection<TblRacuni> _receiptsFilter = new();


        public ObservableCollection<TblRacuni> ReceiptsFilter
        {
            get => _receiptsFilter;
            set
            {
                _receiptsFilter = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SearchSuggestions));
            }
        }


        public IEnumerable<SearchSuggestion> SearchSuggestions =>
            ReceiptsFilter.Select(receipt => new SearchSuggestion
            {
                Title = $"Račun br. {receipt.BrojRacuna}",
                Subtitle = $"{receipt.Datum:dd.MM.yyyy HH:mm} / ",
                Detail = $"{receipt.Kupac}",
                Item = receipt
            });

        private string? _searchText;

        public string? SearchText
        {
            get => _searchText;
            set
            {
                if (_searchText == value)
                    return;

                _searchText = value;
                OnPropertyChanged();

                FilterItems(_searchText);
               
            }
        }

        private bool _isSuggestionsOpen;
        public bool IsSuggestionsOpen
        {
            get => _isSuggestionsOpen;
            set
            {
                if (_isSuggestionsOpen == value) return;
                _isSuggestionsOpen = value;
                OnPropertyChanged();
            }
        }

        public ICommand FirstReceiptCommand { get; }
        public ICommand PreviousReceiptCommand { get; }
        public ICommand NextReceiptCommand { get; }
        public ICommand LastReceiptCommand { get; }

        private async Task NavigateReceiptAsync(int index)
        {
            if (ReceiptsFilter.Count == 0) return;
            if (index < 0 || index >= ReceiptsFilter.Count) return;
            var receipt = ReceiptsFilter[index];
            SelectedReceipt = receipt;
            await LoadReceiptItems(receipt);
        }

        private async Task NavigateRelativeReceiptAsync(int step)
        {
            if (ReceiptsFilter.Count == 0) return;
            int index = SelectedReceipt == null ? -1 : ReceiptsFilter.IndexOf(SelectedReceipt);
            if (index < 0)
                index = step > 0 ? -1 : ReceiptsFilter.Count;
            await NavigateReceiptAsync(index + step);
        }

        // ============================================================
        // IZNOS RAČUNA
        // ============================================================

        private decimal? _iznosRacuna = 0m;

        public decimal? IznosRacuna
        {
            get => _iznosRacuna;
            set
            {
                if (_iznosRacuna == value)
                    return;

                _iznosRacuna = value;
                OnPropertyChanged();
            }
        }

        // ============================================================
        // CONSTRUCTOR
        // ============================================================

        public ReceiptsViewModel()
        {
            FirstReceiptCommand = new AsyncRelayCommand(() => NavigateReceiptAsync(0));
            PreviousReceiptCommand = new AsyncRelayCommand(() => NavigateRelativeReceiptAsync(-1));
            NextReceiptCommand = new AsyncRelayCommand(() => NavigateRelativeReceiptAsync(1));
            LastReceiptCommand = new AsyncRelayCommand(() => NavigateReceiptAsync(ReceiptsFilter.Count - 1));
            _ = Start();
        }

        private async Task Start()
        {
            await LoadReceiptsAsync(null);
        }

        // ============================================================
        // UČITAVANJE RAČUNA
        // ============================================================

        public async Task LoadReceiptsAsync(TblRacuni? selected)
        {
            try
            {
                await using var db = new AppDbContext();

                var receipts = await db.Racuni
                    .AsNoTracking()
                    .OrderByDescending(x => x.BrojRacuna)
                    .ToListAsync();

                var workers = await db.Radnici
                    .AsNoTracking()
                    .ToListAsync();

                foreach (var receipt in receipts)
                {
                    if (!int.TryParse(receipt.Radnik, out int workerId))
                    {
                        receipt.RadnikName = receipt.Radnik ?? string.Empty;
                        continue;
                    }

                    var worker = workers.FirstOrDefault(x => x.IdRadnika == workerId);
                    receipt.RadnikName = worker?.Radnik ?? receipt.Radnik ?? string.Empty;
                }

                Receipts.Clear();

                foreach (var receipt in receipts)
                    Receipts.Add(receipt);

                ApplyFilter();

                if (selected != null)
                    SelectedReceipt = Receipts.FirstOrDefault(x => x.BrojRacuna == selected.BrojRacuna);
                else
                    SelectedReceipt = ReceiptsFilter.FirstOrDefault();

                await LoadReceiptItems(SelectedReceipt);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[RECEIPTS] Greška učitavanja računa: " + ex);

                Receipts.Clear();
                ReceiptsFilter.Clear();
                SelectedReceipt = null;

                await LoadReceiptItems(null);
            }
        }

        // ============================================================
        // UČITAVANJE STAVKI
        // ============================================================

        public async Task LoadReceiptItems(TblRacuni? selectedReceipt)
        {
            ReceiptItems.Clear();
            StavkeRacuna.Clear();
            IznosRacuna = 0m;

            if (selectedReceipt == null)
                return;

            try
            {
                await using var db = new AppDbContext();

                var items = await db.RacunStavka.AsNoTracking()
                    .Where(x => x.BrojRacuna == selectedReceipt.BrojRacuna)
                    .OrderBy(x => x.IdStavke)
                    .ToListAsync();

                decimal total = 0m;

                foreach (var item in items)
                {
                    ReceiptItems.Add(item);

                    total += item.Iznos ?? 0m;

                    StavkeRacuna.Add(new RacunStavka
                    {
                        Name = item.Artikl,
                        Sifra = item.Sifra,
                        BrojRacuna = item.BrojRacuna,
                        Naziv = item.ArtiklNormativ,
                        UnitPrice = item.Cijena,
                        Proizvod = item.VrstaArtikla,
                        JedinicaMjere = item.JedinicaMjere,
                        Quantity = item.Kolicina,
                        PoreskaStopa = item.PoreskaStopa,
                        PorezNaPotrosnju = item.PorezNaPotrosnju
                    });
                }

                IznosRacuna = total;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[RECEIPTS] Greška učitavanja stavki: " + ex);

                ReceiptItems.Clear();
                StavkeRacuna.Clear();
                IznosRacuna = 0m;
            }
        }

        // ============================================================
        // FILTER
        // ============================================================

        public void FilterItems(string? searchText)
        {
            _searchText = searchText;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            string search = (_searchText ?? string.Empty).Trim();

            IEnumerable<TblRacuni> query = Receipts;

            if (!string.IsNullOrWhiteSpace(search))
            {
                query = query.Where(x =>
                    x.BrojRacuna.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    x.Datum.ToString("dd.MM.yyyy").Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    (x.BrojFiskalnogRacuna ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    (x.Kupac ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase));
            }

            ReceiptsFilter = new ObservableCollection<TblRacuni>(query);
        }

        // ============================================================
        // PONOVNA ŠTAMPA
        // ============================================================

        public async Task<FiscalResult> PonovoStampajAsync()
        {
            try
            {
                if (SelectedReceipt == null)
                    return FiscalResult.Failed("Nije odabran račun.");

                if (!IsFiscalized)
                    return FiscalResult.Failed("Račun nije fiskalizovan.");

                if (!CanReprint)
                    return FiscalResult.Failed("Za dodatni primjerak računa koristite Duplikat.");

                if (StavkeRacuna.Count == 0)
                    return FiscalResult.Failed("Odabrani račun nema stavki.");

                return await PonovoStampajHrvatskaAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[REPRINT] Greška: " + ex);
                return FiscalResult.Failed(ex.Message);
            }
        }

        // ============================================================
        // PONOVNA ŠTAMPA - HRVATSKA
        // ============================================================

        private async Task<FiscalResult> PonovoStampajHrvatskaAsync()
        {
            if (SelectedReceipt == null)
                return FiscalResult.Failed("Nije odabran račun.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.BrojRacunaHr))
                return FiscalResult.Failed("Odabrani račun nema spremljen hrvatski broj računa.");

            bool isStorno = string.Equals(SelectedReceipt.TipRacuna, "Storno", StringComparison.OrdinalIgnoreCase);

            FiscalPaymentType paymentType = MapPaymentType(SelectedReceipt.NacinPlacanja);
            FiscalBuyer? buyer = FiscalBuyer.FromReceipt(SelectedReceipt);

            Debug.WriteLine($"[HR REPRINT DEBUG] Broj={SelectedReceipt.BrojRacunaHr}, Tip={SelectedReceipt.TipRacuna}, DB Iznos={SelectedReceipt.Iznos}, IznosRacuna={IznosRacuna}");
            Debug.WriteLine($"[HR REPRINT DEBUG] Stavke={StavkeRacuna.Count}, SumaStavki={StavkeRacuna.Sum(x => (x.Quantity ?? 0m) * (x.UnitPrice ?? 0m))}");

            FiscalRequest request = new FiscalRequest
            {
                Items = StavkeRacuna.ToList(),
                Buyer = buyer,
                Cashier = new FiscalCashier
                {
                    Name = SelectedReceipt.RadnikName ?? SelectedReceipt.Radnik ?? string.Empty
                },
                PaymentType = paymentType,
                TotalAmount = SelectedReceipt.Iznos ?? IznosRacuna ?? 0m,
                InvoiceType = "Normal",
                TransactionType = "Sale"
            };

            CroatiaFiscalSettings settings = CroatiaFiscalSettings.FromProperties();
            var taxCalculator = new CroatiaTaxCalculator(settings);

            IReadOnlyList<CroatiaTaxSummary> taxes;

            if (isStorno)
            {
                var positiveItems = StavkeRacuna.Select(x => new RacunStavka
                {
                    Name = x.Name,
                    Naziv = x.Naziv,
                    Sifra = x.Sifra,
                    Quantity = Math.Abs(x.Quantity ?? 0m),
                    UnitPrice = x.UnitPrice,
                    PoreskaStopa = x.PoreskaStopa,
                    PorezNaPotrosnju = x.PorezNaPotrosnju,
                    JedinicaMjere = x.JedinicaMjere,
                    Proizvod = x.Proizvod
                }).ToList();

                decimal pnpRate = SelectedReceipt.PorezNaPotrosnjuStopa ?? 0m;

                IReadOnlyList<CroatiaTaxSummary> positiveTaxes = await taxCalculator.CalculateAsync(positiveItems, pnpRate);

                taxes = positiveTaxes.Select(x => new CroatiaTaxSummary
                {
                    Rate = x.Rate,
                    IsConsumptionTax = x.IsConsumptionTax,
                    BaseAmount = -Math.Abs(x.BaseAmount),
                    TaxAmount = -Math.Abs(x.TaxAmount)
                }).ToList();
            }
            else
            {
                decimal pnpRate = SelectedReceipt.PorezNaPotrosnjuStopa ?? 0m;
                taxes = await taxCalculator.CalculateAsync(StavkeRacuna.ToList(), pnpRate);
            }

            var builtInvoice = new CroatiaBuiltInvoice
            {
                LocalReceiptNumber = SelectedReceipt.BrojRacuna,
                ReceiptNumberHr = SelectedReceipt.BrojRacunaHr,
                IssueDateTime = SelectedReceipt.Datum,
                Taxes = taxes,
                TotalAmount = SelectedReceipt.Iznos ?? IznosRacuna ?? 0m,
                Buyer = buyer
            };

            var fiscalization = new CroatiaFiscalizationResponse
            {
                Fiscalized = true,
                Jir = SelectedReceipt.Jir,
                Zki = SelectedReceipt.Zki
            };

            var printer = new CroatiaReceiptPrinter(settings);

            bool printed;

            if (isStorno)
            {
                await using var db = new AppDbContext();

                var original = await db.Racuni.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.BrojRefundRacuna == SelectedReceipt.BrojRacunaHr);

                if (original == null)
                    return FiscalResult.Failed($"Nije pronađen originalni račun za storno {SelectedReceipt.BrojRacunaHr}.");

                string originalReceiptNumber = original.BrojRacunaHr ?? original.BrojFiskalnogRacuna ?? original.BrojRacuna.ToString();

                printed = await printer.PrintStornoAsync(request, builtInvoice, fiscalization, originalReceiptNumber);

                if (!printed)
                    return FiscalResult.Failed("Ponovna štampa storno računa nije uspjela.");

                Debug.WriteLine($"[HR STORNO REPRINT] Storno {SelectedReceipt.BrojRacunaHr}, original {originalReceiptNumber}, uspješno ponovo isprintan.");
            }
            else
            {
                printed = await printer.ReprintAsync(request, builtInvoice, fiscalization);

                if (!printed)
                    return FiscalResult.Failed("Ponovna štampa računa nije uspjela.");

                Debug.WriteLine($"[HR REPRINT] Račun {SelectedReceipt.BrojRacunaHr} uspješno ponovo isprintan.");
            }

            return new FiscalResult
            {
                Success = true,
                Fiscalized = true,
                SavedToDatabase = true,
                Printed = true,
                LocalReceiptNumber = SelectedReceipt.BrojRacuna,
                ReceiptNumber = SelectedReceipt.BrojRacunaHr,
                FiscalNumber = SelectedReceipt.Jir,
                FiscalDateTime = SelectedReceipt.Datum
            };
        }

        // ============================================================
        // PONOVNA ŠTAMPA - SRBIJA
        // ============================================================

        private async Task<FiscalResult> PonovoStampajSrbijaAsync()
        {
            var receipt = SelectedReceipt;

            if (receipt == null)
                return FiscalResult.Failed("Nije odabran račun.");

            if (!UsesExternalPrinter)
                return FiscalResult.Failed("Ponovni ispis nije dostupan kada L-PFR štampa fiskalni račun. Koristite fiskalnu kopiju računa.");

            if (string.IsNullOrWhiteSpace(receipt.FiskalniJournal))
                return FiscalResult.Failed("Originalni sadržaj računa nije sačuvan. Koristite fiskalnu kopiju računa.");

            if (string.IsNullOrWhiteSpace(receipt.FiskalniVerificationUrl))
                return FiscalResult.Failed("Odabrani račun nema spremljen Verification URL.");

            var printer = new SerbiaReceiptPrinter();

            bool printed = await printer.ReprintAsync(receipt.FiskalniJournal, receipt.FiskalniVerificationUrl);

            if (!printed)
                return FiscalResult.Failed("Ponovna štampa fiskalnog računa nije uspjela.");

            Debug.WriteLine($"[SR REPRINT] Račun {receipt.BrojRacuna}, PFR={receipt.BrojFiskalnogRacuna} uspješno ponovo isprintan.");

            return new FiscalResult
            {
                Success = true,
                Fiscalized = true,
                FiscalizationStatus = FiscalizationStatus.Fiscalized,
                SavedToDatabase = true,
                Printed = true,
                LocalReceiptNumber = receipt.BrojRacuna,
                ReceiptNumber = receipt.BrojFiskalnogRacuna,
                FiscalNumber = receipt.BrojFiskalnogRacuna,
                FiscalDateTime = receipt.Datum
            };
        }

        private async Task<FiscalResult> PonovoStampajSrbijaRefundAsync()
        {
            var receipt = SelectedReceipt;

            if (receipt == null)
                return FiscalResult.Failed("Nije odabran račun.");

            if (!UsesExternalPrinter)
                return FiscalResult.Failed("Ponovni ispis nije dostupan kada L-PFR štampa fiskalni račun.");

            if (string.IsNullOrWhiteSpace(receipt.BrojRefundRacuna))
                return FiscalResult.Failed("Odabrani račun nema spremljen PFR broj refund računa.");

            if (!receipt.DatumRefundRacuna.HasValue)
                return FiscalResult.Failed("Odabrani račun nema spremljen datum refund računa.");

            if (string.IsNullOrWhiteSpace(receipt.RefundJournal))
                return FiscalResult.Failed("Originalni sadržaj refund računa nije sačuvan.");

            if (string.IsNullOrWhiteSpace(receipt.Jir))
                return FiscalResult.Failed("Odabrani račun nema spremljen Verification URL refund računa.");

            var printer = new SerbiaReceiptPrinter();

            bool printed = await printer.ReprintAsync(receipt.RefundJournal, receipt.Jir);

            if (!printed)
                return FiscalResult.Failed("Ponovna štampa refund računa nije uspjela.");

            Debug.WriteLine($"[SR REFUND REPRINT] Račun {receipt.BrojRacuna}, PFR refund={receipt.BrojRefundRacuna} uspješno ponovo isprintan.");

            return new FiscalResult
            {
                Success = true,
                Fiscalized = true,
                FiscalizationStatus = FiscalizationStatus.Fiscalized,
                SavedToDatabase = true,
                Printed = true,
                LocalReceiptNumber = receipt.BrojRacuna,
                ReceiptNumber = receipt.BrojRefundRacuna,
                FiscalNumber = receipt.BrojRefundRacuna,
                FiscalDateTime = receipt.DatumRefundRacuna.Value
            };
        }

        // ============================================================
        // PONOVNA ŠTAMPA - REPUBLIKA SRPSKA
        // ============================================================

        private async Task<FiscalResult> PonovoStampajRsAsync()
        {
            if (SelectedReceipt == null)
                return FiscalResult.Failed("Nije odabran račun.");

            RsFiscalSettings settings = RsFiscalSettings.FromProperties();

            if (!settings.ExternalPrinter)
                return FiscalResult.Failed("Ponovni ispis nije dostupan kada LPFR štampa fiskalni račun. Koristite fiskalnu kopiju računa.");

            if (SelectedReceipt.DatumFiskalnogDokumenta == null)
                return FiscalResult.Failed("Odabrani račun nema spremljen datum fiskalnog dokumenta.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.BrojFiskalnogRacuna))
                return FiscalResult.Failed("Odabrani račun nema spremljen PFR broj računa.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.BrojacFiskalnogRacuna))
                return FiscalResult.Failed("Odabrani račun nema spremljen brojač fiskalnog računa.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.FiskalniVerificationUrl))
                return FiscalResult.Failed("Odabrani račun nema spremljen Verification URL.");

            await using var db = new AppDbContext();

            var poreskeStope = await db.PoreskeStope
                .AsNoTracking()
                .ToListAsync();

            var reprintItems = new List<RsReceiptReprintItem>();

            foreach (var item in StavkeRacuna)
            {
                if (!item.PoreskaStopa.HasValue)
                    return FiscalResult.Failed($"Artikal '{item.Naziv ?? item.Name}' nema poresku stopu.");

                var poreskaStopa = poreskeStope.FirstOrDefault(x => x.IdStope == item.PoreskaStopa);

                if (poreskaStopa == null)
                    return FiscalResult.Failed($"Poreska stopa za artikal '{item.Naziv ?? item.Name}' nije pronađena.");

                string taxLabel;

                try
                {
                    taxLabel = RsTaxMapper.ToFiscalLabel(item.PoreskaStopa);
                }
                catch (Exception ex)
                {
                    return FiscalResult.Failed($"Neispravna poreska stopa za artikal '{item.Naziv ?? item.Name}': {ex.Message}");
                }

                decimal quantity = item.Quantity ?? 0m;
                decimal unitPrice = item.UnitPrice ?? 0m;

                reprintItems.Add(new RsReceiptReprintItem
                {
                    Name = item.Naziv ?? item.Name ?? string.Empty,
                    Quantity = quantity,
                    UnitPrice = unitPrice,
                    TotalAmount = Math.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero),
                    TaxRateId = item.PoreskaStopa,
                    TaxLabel = taxLabel,
                    TaxName = poreskaStopa.Opis ?? string.Empty,
                    TaxRate = poreskaStopa.Postotak ?? 0m
                });
            }

            var data = new RsReceiptReprintData
            {
                LocalReceiptNumber = SelectedReceipt.BrojRacuna,
                EsirDateTime = SelectedReceipt.DatumFiskalnogDokumenta.Value,
                PfrDateTime = SelectedReceipt.Datum,
                FiscalReceiptNumber = SelectedReceipt.BrojFiskalnogRacuna,
                TotalCounter = SelectedReceipt.BrojacFiskalnogRacuna,
                VerificationUrl = SelectedReceipt.FiskalniVerificationUrl,
                Cashier = SelectedReceipt.RadnikName ?? SelectedReceipt.Radnik ?? string.Empty,
                PaymentType = MapPaymentType(SelectedReceipt.NacinPlacanja),
                TotalAmount = SelectedReceipt.Iznos ?? IznosRacuna ?? 0m,
                Items = reprintItems
            };

            var printer = new RsReceiptPrinter(settings);

            bool printed = printer.Reprint(data);

            if (!printed)
                return FiscalResult.Failed("Ponovna štampa fiskalnog računa Republike Srpske nije uspjela.");

            Debug.WriteLine(
                $"[RS REPRINT] Račun {SelectedReceipt.BrojRacuna}, PFR={SelectedReceipt.BrojFiskalnogRacuna} uspješno ponovo isprintan.");

            return new FiscalResult
            {
                Success = true,
                Fiscalized = true,
                FiscalizationStatus = FiscalizationStatus.Fiscalized,
                SavedToDatabase = true,
                Printed = true,
                LocalReceiptNumber = SelectedReceipt.BrojRacuna,
                ReceiptNumber = SelectedReceipt.BrojFiskalnogRacuna,
                FiscalNumber = SelectedReceipt.BrojFiskalnogRacuna,
                FiscalDateTime = SelectedReceipt.Datum
            };
        }

        private async Task<FiscalResult> PonovoStampajRsRefundAsync()
        {
            if (SelectedReceipt == null)
                return FiscalResult.Failed("Nije odabran račun.");

            RsFiscalSettings settings = RsFiscalSettings.FromProperties();

            if (!settings.ExternalPrinter)
                return FiscalResult.Failed("Ponovni ispis nije dostupan kada LPFR štampa fiskalni račun. Koristite fiskalnu kopiju računa.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.BrojRefundRacuna))
                return FiscalResult.Failed("Odabrani račun nema spremljen PFR broj refund računa.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.BrojRacunaHr))
                return FiscalResult.Failed("Odabrani račun nema spremljen brojač refund računa.");

            if (!SelectedReceipt.DatumRefundRacuna.HasValue)
                return FiscalResult.Failed("Odabrani račun nema spremljen datum refund računa.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.Jir))
                return FiscalResult.Failed("Odabrani račun nema spremljen Verification URL refund računa.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.BrojFiskalnogRacuna))
                return FiscalResult.Failed("Odabrani račun nema spremljen PFR broj originalnog računa.");

            await using var db = new AppDbContext();

            var poreskeStope = await db.PoreskeStope
                .AsNoTracking()
                .ToListAsync();

            var reprintItems = new List<RsReceiptReprintItem>();

            foreach (var item in StavkeRacuna)
            {
                if (!item.PoreskaStopa.HasValue)
                    return FiscalResult.Failed($"Artikal '{item.Naziv ?? item.Name}' nema poresku stopu.");

                var poreskaStopa = poreskeStope.FirstOrDefault(x => x.IdStope == item.PoreskaStopa);

                if (poreskaStopa == null)
                    return FiscalResult.Failed($"Poreska stopa za artikal '{item.Naziv ?? item.Name}' nije pronađena.");

                string taxLabel;

                try
                {
                    taxLabel = RsTaxMapper.ToFiscalLabel(item.PoreskaStopa);
                }
                catch (Exception ex)
                {
                    return FiscalResult.Failed($"Neispravna poreska stopa za artikal '{item.Naziv ?? item.Name}': {ex.Message}");
                }

                decimal quantity = item.Quantity ?? 0m;
                decimal unitPrice = item.UnitPrice ?? 0m;

                reprintItems.Add(new RsReceiptReprintItem
                {
                    Name = item.Naziv ?? item.Name ?? string.Empty,
                    Quantity = quantity,
                    UnitPrice = unitPrice,
                    TotalAmount = Math.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero),
                    TaxRateId = item.PoreskaStopa,
                    TaxLabel = taxLabel,
                    TaxName = poreskaStopa.Opis ?? string.Empty,
                    TaxRate = poreskaStopa.Postotak ?? 0m
                });
            }

            var data = new RsReceiptReprintData
            {
                LocalReceiptNumber = SelectedReceipt.BrojRacuna,
                EsirDateTime = SelectedReceipt.DatumFiskalnogDokumenta ?? SelectedReceipt.Datum,
                PfrDateTime = SelectedReceipt.DatumRefundRacuna.Value,
                FiscalReceiptNumber = SelectedReceipt.BrojRefundRacuna,
                TotalCounter = SelectedReceipt.BrojRacunaHr,
                VerificationUrl = SelectedReceipt.Jir,
                Cashier = SelectedReceipt.RadnikName ?? SelectedReceipt.Radnik ?? string.Empty,
                PaymentType = MapPaymentType(SelectedReceipt.NacinPlacanja),
                TotalAmount = SelectedReceipt.Iznos ?? IznosRacuna ?? 0m,
                Items = reprintItems,
                IsRefund = true,
                ReferentDocumentNumber = SelectedReceipt.BrojFiskalnogRacuna,
                ReferentDocumentDateTime = SelectedReceipt.Datum
            };

            var printer = new RsReceiptPrinter(settings);

            bool printed = printer.Reprint(data);

            if (!printed)
                return FiscalResult.Failed("Ponovna štampa refund računa Republike Srpske nije uspjela.");

            Debug.WriteLine($"[RS REFUND REPRINT] Račun {SelectedReceipt.BrojRacuna}, PFR refund={SelectedReceipt.BrojRefundRacuna} uspješno ponovo isprintan.");

            return new FiscalResult
            {
                Success = true,
                Fiscalized = true,
                FiscalizationStatus = FiscalizationStatus.Fiscalized,
                SavedToDatabase = true,
                Printed = true,
                LocalReceiptNumber = SelectedReceipt.BrojRacuna,
                ReceiptNumber = SelectedReceipt.BrojRefundRacuna,
                FiscalNumber = SelectedReceipt.BrojRefundRacuna,
                FiscalDateTime = SelectedReceipt.DatumRefundRacuna.Value
            };
        }

        // ============================================================
        // FISKALNA KOPIJA
        // ============================================================

        public async Task<FiscalResult> IzdajKopijuAsync()
        {
            if (SelectedReceipt == null)
                return FiscalResult.Failed("Nije odabran račun.");

            if (!CanIssueCopy)
                return FiscalResult.Failed("Fiskalna kopija nije dostupna za odabrani račun.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.BrojFiskalnogRacuna))
                return FiscalResult.Failed("Odabrani račun nema broj fiskalnog računa.");

            if (IsFederation)
                return IzdajKopijuFederacija();

            if (StavkeRacuna.Count == 0)
                return FiscalResult.Failed("Odabrani račun nema stavki.");

            return await IzdajPostojeciRacunAsync("Copy", "Sale");
        }

        private FiscalResult IzdajKopijuFederacija()
        {
            try
            {
                if (SelectedReceipt == null)
                    return FiscalResult.Failed("Nije odabran račun.");

                if (string.IsNullOrWhiteSpace(SelectedReceipt.BrojFiskalnogRacuna))
                    return FiscalResult.Failed("Odabrani račun nema broj fiskalnog računa.");

                string fiscalReceiptNumber = SelectedReceipt.BrojFiskalnogRacuna;
                bool isRefundDuplicate = false;

                if (string.Equals(SelectedReceipt.Reklamiran, "DA", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(SelectedReceipt.BrojRefundRacuna))
                {
                    var popup = new YesNoPopup
                    {
                        Owner = Application.Current.MainWindow,
                        PopupTitle = "Fiskalna kopija",
                        PopupMessage = "Koji dokument želite odštampati kao duplikat?",
                        CancelText = "Originalni račun",
                        ConfirmText = "Reklamirani račun"
                    };

                    bool? result = popup.ShowDialog();

                    if (result == true)
                    {
                        fiscalReceiptNumber = SelectedReceipt.BrojRefundRacuna;
                        isRefundDuplicate = true;
                    }
                }

                FederationFiscalSettings settings = FederationFiscalSettings.FromProperties();
                var client = new FederationFiscalClient(settings);

                FederationFiscalResponse response = client.PrintDuplicate(fiscalReceiptNumber);

                if (!response.Fiscalized || !response.Printed)
                    return FiscalResult.Failed(response.ErrorMessage ?? "Štampanje duplikata fiskalnog računa nije uspjelo.");

                Debug.WriteLine($"[FEDERACIJA/TRING COPY] {(isRefundDuplicate ? "Reklamirani račun" : "Originalni račun")} {fiscalReceiptNumber} uspješno kopiran.");

                return new FiscalResult
                {
                    Success = true,
                    Fiscalized = true,
                    FiscalizationStatus = FiscalizationStatus.Fiscalized,
                    SavedToDatabase = true,
                    Printed = true,
                    LocalReceiptNumber = SelectedReceipt.BrojRacuna,
                    ReceiptNumber = fiscalReceiptNumber,
                    FiscalNumber = fiscalReceiptNumber,
                    FiscalDateTime = isRefundDuplicate ? SelectedReceipt.DatumRefundRacuna ?? SelectedReceipt.Datum : SelectedReceipt.Datum
                };
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[FEDERACIJA/TRING COPY] Greška: " + ex);
                return FiscalResult.Failed(ex.Message);
            }
        }

        // ============================================================
        // STORNO / REFUND
        // ============================================================

        public async Task<FiscalResult> StornirajRacunAsync()
        {
            if (SelectedReceipt == null)
                return FiscalResult.Failed("Nije odabran račun.");

            if (string.Equals(SelectedReceipt.Reklamiran, "DA", StringComparison.OrdinalIgnoreCase))
                return FiscalResult.Failed("Ovaj račun je već storniran odnosno reklamiran.");

            if (string.IsNullOrWhiteSpace(SelectedReceipt.BrojFiskalnogRacuna))
                return FiscalResult.Failed("Račun nema broj fiskalnog računa i nije ga moguće stornirati.");

            if (!CanRefund)
                return FiscalResult.Failed("Odabrani račun nije moguće stornirati.");

            if (StavkeRacuna.Count == 0)
                return FiscalResult.Failed("Odabrani račun nema stavki.");

            string? originalWorker = SelectedReceipt.Radnik;
            FiscalResult result;

            if (IsCroatia)
                result = await StornirajRacunHrvatskaAsync();
            else if (IsSerbia)
                result = await StornirajRacunSrbijaAsync();
            else if (IsRs)
                result = await StornirajRacunRsAsync();
            else if (IsFederation)
                result = await StornirajRacunFederacijaAsync();
            else
                return FiscalResult.Failed("Storno nije podržan za odabranu državu.");

            if (result.SavedToDatabase && int.TryParse(originalWorker, out int workerId))
                _ = Caupo.Server.MobileUpdatesService.NotifyWaiterTurnoverChangedAsync(workerId);

            return result;
        }


        private async Task<FiscalResult> StornirajRacunHrvatskaAsync()
        {
            if (SelectedReceipt == null)
                return FiscalResult.Failed("Nije odabran račun.");

            try
            {
                var service = new CroatiaFiscalService();

                return await service.StornirajRacunAsync(SelectedReceipt.BrojRacuna, Globals.ulogovaniKorisnik.IdRadnika);
            }
            catch (FiscalDatabaseFatalException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HR STORNO] Greška: " + ex);
                return FiscalResult.Failed(ex.Message);
            }
        }

        private async Task<FiscalResult> StornirajRacunSrbijaAsync()
        {
            var receipt = SelectedReceipt;
            if (receipt == null)
                return FiscalResult.Failed("Nije odabran račun.");

            try
            {
                var payment = MapPaymentType(receipt.NacinPlacanja);
                bool povrat = false;

                if (payment is FiscalPaymentType.Card or FiscalPaymentType.WireTransfer)
                {
                    var popup = new YesNoPopup
                    {
                        Owner = Application.Current.MainWindow,
                        PopupTitle = string.Empty,
                        PopupMessage = "Da li se novac vraća kupcu?",
                        CancelText = "NE",
                        ConfirmText = "DA"
                    };

                    bool kliknutoNe = false;
                    popup.CancelButton.Click += (_, _) => kliknutoNe = true;
                    povrat = popup.ShowDialog() == true;

                    if (!povrat && !kliknutoNe)
                        return FiscalResult.Failed("Storno je otkazan.");
                }

                FiscalBuyer? buyer;

                if (!povrat)
                {
                    string pib = Properties.Settings.Default.JIB?.Trim() ?? string.Empty;

                    if (pib.Length != 9 || pib == "000000000" || pib.Any(c => c < '0' || c > '9'))
                        return FiscalResult.Failed("Provjerite PIB firme u podešavanjima. PIB mora sadržavati 9 cifara.");

                    buyer = new FiscalBuyer
                    {
                        Name = Properties.Settings.Default.Firma?.Trim(),
                        TaxId = pib
                    };

                    if (buyer.IsCitizen)
                        return FiscalResult.Failed("Provjerite naziv firme u podešavanjima.");
                }
                else
                {
                    buyer = FiscalBuyer.FromReceipt(receipt);
                    bool isCitizen = new FiscalBuyer { Name = receipt.Kupac }.IsCitizen;

                    if (!isCitizen && buyer == null)
                        return FiscalResult.Failed("Na originalnom računu nije spremljena fiskalna identifikacija kupca.");
                }

                if (!ReferenceEquals(receipt, SelectedReceipt) || !CanRefund || StavkeRacuna.Count == 0 ||
                    StavkeRacuna.Any(x => x.BrojRacuna != receipt.BrojRacuna))
                    return FiscalResult.Failed("Ponovo odaberite račun za storno.");

                var request = new FiscalRequest
                {
                    Items = StavkeRacuna.ToList(),
                    Buyer = buyer,
                    Cashier = new FiscalCashier
                    {
                        Id = Globals.ulogovaniKorisnik.IdRadnika,
                        Name = Globals.ulogovaniKorisnik.Radnik,
                        IdentificationNumber = Globals.ulogovaniKorisnik.IB
                    },
                    PaymentType = payment,
                    TotalAmount = StavkeRacuna.Sum(x => x.TotalAmount ?? 0m),
                    InvoiceType = "Normal",
                    TransactionType = "Refund",
                    ReferentDocumentNumber = receipt.BrojFiskalnogRacuna,
                    ReferentDocumentDateTime = receipt.Datum
                };

                var service = FiscalServiceFactory.Create(Country);
                return await service.IzdajRacunAsync(request);
            }
            catch (FiscalDatabaseFatalException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SRBIJA STORNO] Greška: " + ex);
                return FiscalResult.Failed(ex.Message);
            }
        }

        private async Task<FiscalResult> StornirajRacunRsAsync()
        {
            return await IzdajPostojeciRacunAsync("Normal", "Refund");
        }

        private async Task<FiscalResult> StornirajRacunFederacijaAsync()
        {
            return await IzdajPostojeciRacunAsync("Normal", "Refund");
        }

        // ============================================================
        // HRVATSKA - NAKNADNA FISKALIZACIJA
        // ============================================================

        public async Task<FiscalResult> NaknadnoFiskalizujAsync()
        {
            try
            {
                if (SelectedReceipt == null)
                    return FiscalResult.Failed("Nije odabran račun.");

                if (!IsCroatia)
                    return FiscalResult.Failed("Naknadna fiskalizacija dostupna je samo za Hrvatsku.");

                if (IsFiscalized)
                    return FiscalResult.Failed("Odabrani račun je već fiskalizovan.");

                if (StavkeRacuna.Count == 0)
                    return FiscalResult.Failed("Odabrani račun nema stavki.");

                int localReceiptNumber = SelectedReceipt.BrojRacuna;

                if (Application.Current is not App app || app.CroatiaFiscalWorker == null)
                    return FiscalResult.Failed("Servis naknadne fiskalizacije nije pokrenut.");

                CroatiaFiscalizationResponse response = await app.CroatiaFiscalWorker.FiscalizeManuallyAsync(localReceiptNumber);

                if (!response.Fiscalized || string.IsNullOrWhiteSpace(response.Jir))
                    return FiscalResult.Failed(response.ErrorMessage ?? "CIS nije potvrdio fiskalizaciju računa.");

                return new FiscalResult
                {
                    Success = true,
                    Fiscalized = true,
                    FiscalizationStatus = FiscalizationStatus.Fiscalized,
                    SavedToDatabase = true,
                    Printed = false,
                    LocalReceiptNumber = localReceiptNumber,
                    ReceiptNumber = SelectedReceipt.BrojRacunaHr,
                    FiscalNumber = response.Jir,
                    FiscalDateTime = DateTime.Now
                };
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HR MANUAL FISCALIZATION] Greška: " + ex);
                return FiscalResult.Failed(ex.Message);
            }
        }
        // ============================================================
        // HRVATSKA - Prestanak naknadne fiskalizacije (Impossible)
        // ============================================================
        public async Task<FiscalResult> MarkImpossibleAsync(TblRadnici confirmedWorker)
        {
            try
            {
                if (SelectedReceipt == null)
                    return FiscalResult.Failed("Nije odabran račun.");

                if (!IsCroatia)
                    return FiscalResult.Failed("Ova opcija dostupna je samo za Hrvatsku.");

                if (confirmedWorker == null ||
                    !string.Equals(confirmedWorker.Dozvole, "Administrator", StringComparison.OrdinalIgnoreCase))
                {
                    return FiscalResult.Failed("Za ovu akciju potrebna je administratorska autorizacija.");
                }

                if (!string.Equals(
                        SelectedReceipt.Fiskalizovan,
                        FiscalizationStatus.NotFiscalized.ToString(),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return FiscalResult.Failed("Račun više nije na čekanju za fiskalizaciju.");
                }

                if (Application.Current is not App app || app.CroatiaFiscalWorker == null)
                    return FiscalResult.Failed("Servis naknadne fiskalizacije nije pokrenut.");

                int localReceiptNumber = SelectedReceipt.BrojRacuna;
                string? receiptNumber = SelectedReceipt.BrojRacunaHr;

                await app.CroatiaFiscalWorker.MarkImpossibleManuallyAsync(localReceiptNumber);

                await AuditLogService.WriteAsync(
                    dogadjaj: "HR_FISCALIZATION_IMPOSSIBLE",
                    detalji: "Prekinuti dalji pokušaji naknadne fiskalizacije.",
                    idRadnika: confirmedWorker.IdRadnika,
                    radnik: confirmedWorker.Radnik,
                    brojRacuna: localReceiptNumber);

                return new FiscalResult
                {
                    Success = true,
                    Fiscalized = false,
                    FiscalizationStatus = FiscalizationStatus.Impossible,
                    SavedToDatabase = true,
                    Printed = false,
                    LocalReceiptNumber = localReceiptNumber,
                    ReceiptNumber = receiptNumber
                };
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[HR IMPOSSIBLE] Greška: " + ex);
                return FiscalResult.Failed(ex.Message);
            }
        }

        // ============================================================
        // POSTOJEĆI FISKALNI DOKUMENT
        // PRIVREMENO: COPY / REFUND
        // ============================================================

        private async Task<FiscalResult> IzdajPostojeciRacunAsync(string invoiceType, string transactionType)
        {
            try
            {
                var receipt = SelectedReceipt;

                if (receipt == null)
                    return FiscalResult.Failed("Nije odabran račun.");

                var payment = MapPaymentType(receipt.NacinPlacanja);

                bool rsRefund = IsRs && invoiceType == "Normal" && transactionType == "Refund";
                bool useSeller = rsRefund && payment == FiscalPaymentType.Cash;

                if (rsRefund && (payment == FiscalPaymentType.Card || payment == FiscalPaymentType.WireTransfer))
                {
                    var popup = new YesNoPopup
                    {
                        Owner = Application.Current.MainWindow,
                        PopupTitle = string.Empty,
                        PopupMessage = "Da li je račun već naplaćen?",
                        CancelText = "NE",
                        ConfirmText = "DA"
                    };

                    bool clickedNo = false;

                    popup.CancelButton.Click += (_, _) => clickedNo = true;

                    if (popup.ShowDialog() != true && !clickedNo)
                        return FiscalResult.Failed("Storno je otkazan.");

                    useSeller = clickedNo;
                }

                bool isCitizen = new FiscalBuyer { Name = receipt.Kupac }.IsCitizen;
                FiscalBuyer? fiscalBuyer = rsRefund && isCitizen ? null : FiscalBuyer.FromReceipt(receipt);

                if (useSeller)
                {
                    string jib = Properties.Settings.Default.JIB?.Trim() ?? string.Empty;

                    if (jib.Length != 13 || jib == "0000000000000" || jib.Any(c => c < '0' || c > '9'))
                        return FiscalResult.Failed("Provjerite JIB firme u podešavanjima. JIB mora sadržavati 13 cifara.");

                    fiscalBuyer = new FiscalBuyer
                    {
                        Name = Properties.Settings.Default.Firma?.Trim(),
                        TaxId = jib
                    };

                    if (fiscalBuyer.IsCitizen)
                        return FiscalResult.Failed("Provjerite naziv firme u podešavanjima.");
                }
                else if (!isCitizen && fiscalBuyer == null)
                {
                    if (IsSerbia)
                        return FiscalResult.Failed("Na originalnom računu nije spremljena fiskalna identifikacija kupca.");

                    await using var db = new AppDbContext();

                    var query = db.Kupci.AsNoTracking().Where(x => x.Kupac == receipt.Kupac);
                    var matches = await query.Take(rsRefund ? 2 : 1).ToListAsync();

                    if (matches.Count > 1)
                        return FiscalResult.Failed("Više kupaca ima isti naziv. Nije moguće utvrditi JIB za refundaciju.");

                    var kupac = matches.FirstOrDefault();

                    if (kupac != null)
                    {
                        fiscalBuyer = new FiscalBuyer
                        {
                            Name = kupac.Kupac,
                            TaxId = kupac.JIB,
                            VatId = kupac.PDV,
                            Address = kupac.Adresa,
                            City = kupac.Mjesto,
                            Jbkjs = kupac.JBKJS
                        };
                    }
                }

                if (rsRefund && !useSeller && !isCitizen && string.IsNullOrWhiteSpace(fiscalBuyer?.TaxId))
                    return FiscalResult.Failed("Nedostaje JIB kupca za refundaciju.");

                if (!ReferenceEquals(receipt, SelectedReceipt))
                    return FiscalResult.Failed("Odabrani račun se promijenio. Ponovo odaberite račun.");

                var request = new FiscalRequest
                {
                    Items = StavkeRacuna.ToList(),
                    Buyer = fiscalBuyer,
                    Cashier = new FiscalCashier
                    {
                        Id = Globals.ulogovaniKorisnik.IdRadnika,
                        Name = Globals.ulogovaniKorisnik.Radnik,
                        IdentificationNumber = Globals.ulogovaniKorisnik.IB
                    },
                    PaymentType = payment,
                    TotalAmount = IznosRacuna ?? 0m,
                    InvoiceType = invoiceType,
                    TransactionType = transactionType,
                    ReferentDocumentNumber = receipt.BrojFiskalnogRacuna,
                    ReferentDocumentDateTime = receipt.Datum
                };

                IFiscalService fiscalService = FiscalServiceFactory.Create(Properties.Settings.Default.Country);

                FiscalResult result = await fiscalService.IzdajRacunAsync(request);

                Debug.WriteLine($"[RECEIPTS FISCAL] InvoiceType={invoiceType}, TransactionType={transactionType}, Success={result.Success}, Fiscalized={result.Fiscalized}, Saved={result.SavedToDatabase}, Printed={result.Printed}, FiscalNumber={result.FiscalNumber}");

                return result;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[RECEIPTS FISCAL] Greška: " + ex);
                return FiscalResult.Failed(ex.Message);
            }
        }

        // ============================================================
        // NAČIN PLAĆANJA
        // ============================================================

        private static FiscalPaymentType MapPaymentType(int? paymentType)
        {
            return paymentType switch
            {
                0 => FiscalPaymentType.Cash,
                1 => FiscalPaymentType.Card,
                2 => FiscalPaymentType.Check,
                3 => FiscalPaymentType.WireTransfer,
                4 => FiscalPaymentType.Other,
                _ => throw new FiscalException($"Nepoznat način plaćanja: {paymentType}.")
            };
        }

        // ============================================================
        // PROPERTY CHANGED
        // ============================================================

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}