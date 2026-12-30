using Caupo.Data;
using Caupo.Helpers;
using Caupo.Properties;
using Caupo.Services;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Printing;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using static Caupo.Data.DatabaseTables;
using SearchSuggestion = Caupo.UserControls.SearchSuggestion;

namespace Caupo.ViewModels
{
    public class BeverageInPageViewModel : INotifyPropertyChanged
    {
        // STANJE I PODACI

        private TblUlaz? _selectedStockIn;
        private TblUlazStavke? _selectedStockInItem;
        private TblArtikli? _selectedArticle;
        private string? _searchText, _searchArticleText, _savedHeader;
        private bool _hasUnsavedChanges, _isBusy;
        private int _originalBrojUlaza;

        private Dictionary<int, TblPoreskeStope> _poreskeStope = new();

        public TblFirma Klijent { get; private set; } = new();

        public TblDobavljaci? SelectedSupplier
        {
            get => Suppliers.FirstOrDefault(s =>
                s.IdDobavljaca.ToString() == SelectedStockIn?.Dobavljac);

            set
            {
                if (SelectedStockIn == null || value == null) return;

                string id = value.IdDobavljaca.ToString();

                if (SelectedStockIn.Dobavljac == id) return;

                bool promjenaPDVStatusa = SelectedStockIn.DobavljacPDVObveznik != value.PDVObveznik;

                SelectedStockIn.Dobavljac = id;
                SelectedStockIn.DobavljacPDVObveznik = value.PDVObveznik;

                if (promjenaPDVStatusa)
                {
                    foreach (var stavka in StockInItems)
                        ApplyItemValues(stavka, stavka.CijenaSaUPDV, stavka.Kolicina, stavka.Rabat);

                    System.Windows.Data.CollectionViewSource.GetDefaultView(StockInItems).Refresh();

                    RefreshTotals();

                    HasUnsavedChanges = true;
                }

                OnPropertyChanged();
                OnPropertyChanged(nameof(HasUnsavedChanges));

                NotifyCommands();
            }
        }

        public ObservableCollection<TblDobavljaci> Suppliers { get; } = new();
        public ObservableCollection<TblUlaz> StockIn { get; } = new();
        public ObservableCollection<TblUlaz> StockInFilter { get; } = new();
        public ObservableCollection<TblUlazStavke> StockInItems { get; } = new();
        public ObservableCollection<TblArtikli> Artikli { get; } = new();
        public ObservableCollection<TblArtikli> ArtikliFilter { get; } = new();

        public bool PDVKorisnik => Settings.Default.PDVKorisnik == "DA";

        public bool SupportsCalculation => Settings.Default.Country != "Hrvatska";

        public IEnumerable<SearchSuggestion> SearchSuggestions =>
            StockInFilter.Select(ulaz => new SearchSuggestion
            {
                Title = Suppliers.FirstOrDefault(s =>
                    s.IdDobavljaca.ToString() == ulaz.Dobavljac)?.Dobavljac ?? string.Empty,
                Subtitle = ulaz.BrojUlaza.ToString(),
                Detail = ulaz.Datum.ToString("dd.MM.yyyy"),
                Item = ulaz
            });

        public TblUlaz? SelectedStockIn
        {
            get => _selectedStockIn;
            set
            {
                if (ReferenceEquals(_selectedStockIn, value)) return;

                _selectedStockIn = value;
                _originalBrojUlaza = value?.BrojUlaza ?? 0;
                _savedHeader = value == null ? null : HeaderFingerprint(value);

                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedSupplier));
                OnPropertyChanged(nameof(CanEdit));
                OnPropertyChanged(nameof(HasUnsavedChanges));

                NotifyCommands();
            }
        }

        public TblUlazStavke? SelectedStockInItem
        {
            get => _selectedStockInItem;
            set
            {
                if (ReferenceEquals(_selectedStockInItem, value)) return;

                _selectedStockInItem = value;

                OnPropertyChanged();
                NotifyCommands();
            }
        }

        public TblArtikli? SelectedArticle
        {
            get => _selectedArticle;
            set
            {
                if (ReferenceEquals(_selectedArticle, value)) return;

                _selectedArticle = value;

                OnPropertyChanged();
                NotifyCommands();
            }
        }

        public string? SearchText
        {
            get => _searchText;
            set
            {
                if (_searchText == value) return;

                _searchText = value;

                OnPropertyChanged();
                FilterItems(value);
            }
        }

        public string? SearchArticleText
        {
            get => _searchArticleText;
            set
            {
                if (_searchArticleText == value) return;

                _searchArticleText = value;

                OnPropertyChanged();
                FilterArticleItems(value);
            }
        }

        public bool HasUnsavedChanges
        {
            get => _hasUnsavedChanges ||
                (SelectedStockIn != null && _savedHeader != null &&
                 HeaderFingerprint(SelectedStockIn) != _savedHeader);

            private set
            {
                _hasUnsavedChanges = value;

                OnPropertyChanged();
                NotifyCommands();
            }
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (_isBusy == value) return;

                _isBusy = value;

                OnPropertyChanged();
                OnPropertyChanged(nameof(CanEdit));

                NotifyCommands();
            }
        }

        public bool CanEdit => !IsBusy && SelectedStockIn != null;

        public decimal? IznosRacuna => StockInItems.Sum(s => s.IznosBezUPDV);
        public decimal IznosPDV => StockInItems.Sum(s => s.IznosUPDVa);
        public decimal UkupanIznos => StockInItems.Sum(s => s.IznosBezUPDV + s.IznosUPDVa);

        public decimal EnteredPrice { get; set; }
        public decimal EnteredQuantity { get; set; }
        public decimal EnteredDiscount { get; set; }

        // KOMANDE I DIJALOZI

        public IAsyncRelayCommand AddNewStockInCommand { get; }
        public IAsyncRelayCommand SaveStockInCommand { get; }
        public IRelayCommand<TblUlazStavke> DeleteArticleCommand { get; }
        public IAsyncRelayCommand FirstStockInCommand { get; }
        public IAsyncRelayCommand PreviousStockInCommand { get; }
        public IAsyncRelayCommand NextStockInCommand { get; }
        public IAsyncRelayCommand LastStockInCommand { get; }
        public IRelayCommand AddArticleCommand { get; }
        public IRelayCommand EditStockInItemCommand { get; }
        public IRelayCommand PrintStockInCommand { get; }
        public IRelayCommand PrintCalculationCommand { get; }
        public IAsyncRelayCommand DiscardChangesCommand { get; }

        public event Func<string, bool>? ShowDeletePopupRequested;
        public event Func<string, bool>? ConfirmDiscardRequested;
        public event Func<TblArtikli, (bool Accepted, decimal Price, decimal Quantity, decimal Discount)>? AddArticleRequested;
        public event Func<TblUlazStavke, (bool Accepted, decimal Price, decimal Quantity, decimal Discount)>? EditItemRequested;
        public event EventHandler<string?>? ErrorOccurred;
        public event EventHandler<string?>? InformationOccurred;
        public event PropertyChangedEventHandler? PropertyChanged;

        public BeverageInPageViewModel()
        {
            AddNewStockInCommand = new AsyncRelayCommand(AddNewStockInAsync, () => !IsBusy);
            SaveStockInCommand = new AsyncRelayCommand(SaveSelectedStockInAsync, () => CanEdit);
            DeleteArticleCommand = new RelayCommand<TblUlazStavke>(DeleteStockInItem, s => s != null && CanEdit);

            FirstStockInCommand = new AsyncRelayCommand(() => NavigateToEndAsync(false),
                () => !IsBusy && StockInFilter.Count > 0);

            PreviousStockInCommand = new AsyncRelayCommand(() => NavigateAsync(-1), () => !IsBusy);
            NextStockInCommand = new AsyncRelayCommand(() => NavigateAsync(1), () => !IsBusy);

            LastStockInCommand = new AsyncRelayCommand(() => NavigateToEndAsync(true),
                () => !IsBusy && StockInFilter.Count > 0);

            AddArticleCommand = new RelayCommand(RequestAddArticle, () => CanEdit && SelectedArticle != null);
            EditStockInItemCommand = new RelayCommand(RequestEditItem, () => CanEdit && SelectedStockInItem != null);

            PrintStockInCommand = new RelayCommand(PrintCurrentStockIn);

            PrintCalculationCommand = new RelayCommand(PrintCurrentCalculation);

            DiscardChangesCommand = new AsyncRelayCommand(DiscardChangesAsync,
                () => HasUnsavedChanges && !IsBusy);

            StockInItems.CollectionChanged += (_, _) => RefreshTotals();
        }

        private void RefreshTotals()
        {
            OnPropertyChanged(nameof(IznosRacuna));
            OnPropertyChanged(nameof(IznosPDV));
            OnPropertyChanged(nameof(UkupanIznos));
        }

        // INICIJALIZACIJA I UČITAVANJE

        public async Task Start()
        {
            await LoadArticlesAsync();
            await LoadSuppliersAsync();
            await LoadFirmaAsync();
        }

        public async Task InitializeAsync(int brojUlaza = 0)
        {
            if (IsBusy) return;

            IsBusy = true;

            try
            {
                await Start();
                await LoadStockInAsync(brojUlaza);
            }
            catch (Exception ex)
            {
                ReportError("Učitavanje ulaza nije uspjelo.", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public async Task LoadFirmaAsync()
        {
            using var db = new AppDbContext();

            Klijent = await db.Firma.AsNoTracking().FirstOrDefaultAsync() ?? new TblFirma();

            OnPropertyChanged(nameof(Klijent));
        }

        public async Task LoadSuppliersAsync()
        {
            using var db = new AppDbContext();

            var rows = await db.Dobavljaci.AsNoTracking()
                .OrderBy(x => x.Dobavljac)
                .ToListAsync();

            Suppliers.Clear();

            foreach (var row in rows)
                Suppliers.Add(row);

            OnPropertyChanged(nameof(SelectedSupplier));
        }

        public async Task LoadArticlesAsync()
        {
            using var db = new AppDbContext();

            _poreskeStope = await db.PoreskeStope.AsNoTracking()
                .ToDictionaryAsync(x => x.IdStope);

            var rows = await db.Artikli.AsNoTracking()
                .Where(a => a.VrstaArtikla == 0)
                .OrderBy(a => a.Artikl)
                .ToListAsync();

            Artikli.Clear();

            foreach (var row in rows)
                Artikli.Add(row);

            FilterArticleItems(SearchArticleText);

            SelectedArticle = ArtikliFilter.FirstOrDefault();
        }

        public async Task LoadStockInAsync(int brojulaza)
        {
            using var db = new AppDbContext();

            var rows = await db.Ulaz.AsNoTracking()
                .OrderBy(x => x.BrojUlaza)
                .ToListAsync();

            var radnici = await db.Radnici.AsNoTracking().ToListAsync();

            StockIn.Clear();

            foreach (var row in rows)
            {
                row.RadnikName = radnici.FirstOrDefault(r =>
                    r.IdRadnika.ToString() == row.Radnik)?.Radnik ?? string.Empty;

                StockIn.Add(row);
            }

            FilterItems(SearchText);

            var selected = brojulaza != 0
                ? StockIn.FirstOrDefault(x => x.BrojUlaza == brojulaza)
                : StockIn.LastOrDefault();

            SelectedStockIn = selected;

            await LoadStockInItems(selected);

            HasUnsavedChanges = false;
        }

        public async Task LoadStockInItems(TblUlaz? selectedulaz)
        {
            StockInItems.Clear();
            SelectedStockInItem = null;

            if (selectedulaz == null) return;

            using var db = new AppDbContext();

            var rows = await db.UlazStavke.AsNoTracking()
                .Where(s => s.BrojUlaza == selectedulaz.BrojUlaza)
                .OrderBy(s => s.RedniBroj)
                .ToListAsync();

            foreach (var row in rows)
            {
                row.ObracunPDV = PDVKorisnik;

                row.PoreskaStopaPostotak = row.PoreskaStopa.HasValue
                    ? _poreskeStope.GetValueOrDefault(row.PoreskaStopa.Value)?.Postotak
                    : null;

                StockInItems.Add(row);
            }

            RefreshTotals();
        }

        // ODABIR, NAVIGACIJA I PRETRAGA

        public async Task SelectStockInAsync(TblUlaz? ulaz)
        {
            if (IsBusy || ReferenceEquals(SelectedStockIn, ulaz)) return;
            if (!CanLeaveCurrent()) return;

            IsBusy = true;

            try
            {
                SelectedStockIn = ulaz;

                await LoadStockInItems(ulaz);

                HasUnsavedChanges = false;
            }
            catch (Exception ex)
            {
                ReportError("Učitavanje odabranog ulaza nije uspjelo.", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private static string HeaderFingerprint(TblUlaz x) =>
            string.Join("|", x.Datum.Ticks, x.DatumFakture?.Ticks,
            x.DatumDokumenta?.Ticks, x.Dobavljac, x.DobavljacPDVObveznik,
            x.BrojFakture, x.IznosFakture, x.Locked);

        private bool CanLeaveCurrent() => !HasUnsavedChanges ||
            (ConfirmDiscardRequested?.Invoke("Postoje nespremljene promjene. Odbaciti ih?") ?? false);

        private async Task NavigateAsync(int direction)
        {
            if (SelectedStockIn == null || StockInFilter.Count == 0) return;

            int index = StockInFilter.IndexOf(SelectedStockIn);
            int next = index + direction;

            if (next >= 0 && next < StockInFilter.Count)
                await SelectStockInAsync(StockInFilter[next]);
        }

        private async Task NavigateToEndAsync(bool last)
        {
            if (StockInFilter.Count == 0) return;

            await SelectStockInAsync(last ? StockInFilter[^1] : StockInFilter[0]);
        }

        public void FilterItems(string? searchtext)
        {
            string q = (searchtext ?? string.Empty).Trim();

            var rows = StockIn.Where(x =>
                string.IsNullOrEmpty(q) ||
                x.BrojUlaza.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.Datum.ToString("dd.MM.yyyy").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                Suppliers.Any(s =>
                    s.IdDobavljaca.ToString() == x.Dobavljac &&
                    (s.Dobavljac?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)))
                .ToList();

            StockInFilter.Clear();

            foreach (var row in rows)
                StockInFilter.Add(row);

            FirstStockInCommand.NotifyCanExecuteChanged();
            LastStockInCommand.NotifyCanExecuteChanged();

            OnPropertyChanged(nameof(SearchSuggestions));
        }

        public void FilterArticleItems(string? searcharticletext)
        {
            string q = (searcharticletext ?? string.Empty).Trim();

            var rows = Artikli.Where(x =>
                string.IsNullOrEmpty(q) ||
                (x.Sifra?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (x.Artikl?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToList();

            ArtikliFilter.Clear();

            foreach (var row in rows)
                ArtikliFilter.Add(row);
        }

        // NOVI ULAZ

        private async Task AddNewStockInAsync()
        {
            if (!CanLeaveCurrent()) return;

            IsBusy = true;

            try
            {
                using var db = new AppDbContext();

                int max = await db.Ulaz.MaxAsync(x => (int?)x.BrojUlaza) ?? 0;

                var row = new TblUlaz
                {
                    BrojUlaza = max + 1,
                    Datum = DateTime.Today,
                    DatumFakture = null,
                    DatumDokumenta = DateTime.Today,
                    Radnik = Globals.ulogovaniKorisnik.IdRadnika.ToString(),
                    RadnikName = Globals.ulogovaniKorisnik.Radnik
                };

                StockIn.Add(row);
                FilterItems(SearchText);

                SelectedStockIn = row;

                StockInItems.Clear();
                SelectedStockInItem = null;

                HasUnsavedChanges = true;
            }
            catch (Exception ex)
            {
                ReportError("Kreiranje novog ulaza nije uspjelo.", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        // STAVKE ULAZA

        private void RequestAddArticle()
        {
            if (SelectedArticle == null || !CanEdit) return;

            var result = AddArticleRequested?.Invoke(SelectedArticle);

            if (result is { Accepted: true } v)
                AddArticle(SelectedArticle, v.Price, v.Quantity, v.Discount);
        }

        private void RequestEditItem()
        {
            if (SelectedStockInItem == null || !CanEdit) return;

            var result = EditItemRequested?.Invoke(SelectedStockInItem);

            if (result is { Accepted: true } v)
                UpdateStockInItem(SelectedStockInItem, v.Price, v.Quantity, v.Discount);
        }

        public void AddArticle(TblArtikli article, decimal price, decimal quantity, decimal discount)
        {
            if (!CanEdit || !ValidateItem(price, quantity, discount)) return;

            if (!article.PoreskaStopa.HasValue ||
                !_poreskeStope.TryGetValue(article.PoreskaStopa.Value, out var stopa) ||
                !stopa.Postotak.HasValue || stopa.Postotak.Value < 0m)
            {
                OnErrorOccurred($"Provjerite poresku stopu artikla '{article.Artikl}'.");
                return;
            }

            var row = new TblUlazStavke
            {
                BrojUlaza = SelectedStockIn!.BrojUlaza,
                ObracunPDV = PDVKorisnik,
                Artikl = article.Artikl,
                Sifra = article.Sifra,
                Kolicina = quantity,
                Cijena = article.Normativ > 0m ? article.Cijena / article.Normativ : article.Cijena,
                VrstaArtikla = article.VrstaArtikla,
                JedinicaMjere = article.JedinicaMjere,
                PoreskaStopa = article.PoreskaStopa,
                PoreskaStopaPostotak = stopa.Postotak.Value,
                NivelacijaID = 0
            };

            ApplyItemValues(row, price, quantity, discount);

            StockInItems.Add(row);

            HasUnsavedChanges = true;
        }

        public void UpdateStockInItem(TblUlazStavke row, decimal price, decimal quantity, decimal discount)
        {
            if (!CanEdit || !StockInItems.Contains(row) ||
                !ValidateItem(price, quantity, discount))
                return;

            if (row.ObracunPDV &&
                (!row.PoreskaStopaPostotak.HasValue || row.PoreskaStopaPostotak.Value < 0m))
            {
                OnErrorOccurred($"Provjerite poresku stopu artikla '{row.Artikl}'.");
                return;
            }

            ApplyItemValues(row, price, quantity, discount);

            System.Windows.Data.CollectionViewSource.GetDefaultView(StockInItems).Refresh();

            RefreshTotals();

            HasUnsavedChanges = true;
        }

        private void ApplyItemValues(TblUlazStavke row, decimal price, decimal quantity, decimal discount)
        {
            bool obracunUlaznogPDV = row.ObracunPDV && SelectedStockIn?.DobavljacPDVObveznik == true;

            decimal stopa = obracunUlaznogPDV ? row.PoreskaStopaPostotak!.Value : 0m;

            decimal faktorRabata = 1m - discount / 100m;
            decimal cijenaBezPDV = price / (1m + stopa / 100m);

            decimal ukupanIznos = price * quantity * faktorRabata;
            decimal iznosBezPDV = cijenaBezPDV * quantity * faktorRabata;

            row.Kolicina = quantity;
            row.Rabat = discount;
            row.CijenaSaUPDV = price;
            row.CijenaBezUPDV = cijenaBezPDV;
            row.IznosBezUPDV = iznosBezPDV;
            row.IznosUPDVa = obracunUlaznogPDV ? ukupanIznos - iznosBezPDV : 0m;
        }

        private bool ValidateItem(decimal price, decimal quantity, decimal discount)
        {
            if (price >= 0m && quantity > 0m && discount >= 0m && discount <= 100m)
                return true;

            OnErrorOccurred("Količina mora biti veća od nule, cijena nenegativna, a rabat između 0 i 100%.");

            return false;
        }

        private void DeleteStockInItem(TblUlazStavke? row)
        {
            if (row == null || !CanEdit || !StockInItems.Contains(row)) return;

            if (ShowDeletePopupRequested?.Invoke(row.Artikl ?? "") != true)
                return;

            StockInItems.Remove(row);

            HasUnsavedChanges = true;
        }

        // TRANSAKCIJSKO SPREMANJE

        public async Task SaveSelectedStockInAsync()
        {
            if (SelectedStockIn == null || IsBusy) return;

            var edited = SelectedStockIn;

            if (SelectedSupplier == null)
            {
                OnErrorOccurred("Odaberite dobavljača.");
                return;
            }

            if (string.IsNullOrWhiteSpace(edited.BrojFakture))
            {
                OnErrorOccurred("Unesite broj fakture.");
                return;
            }

            if (!edited.DatumFakture.HasValue)
            {
                OnErrorOccurred("Unesite datum fakture.");
                return;
            }

            if (!edited.DatumDokumenta.HasValue)
            {
                OnErrorOccurred("Unesite datum izrade dokumenta.");
                return;
            }

            if (StockInItems.Any(s => s.Kolicina <= 0m))
            {
                OnErrorOccurred("Sve stavke moraju imati količinu veću od nule.");
                return;
            }

            IsBusy = true;

            bool ulazSpremljen = false;

            try
            {
                using var db = new AppDbContext();

                await using var transaction = await db.Database.BeginTransactionAsync();

                TblUlaz? existing = null;

                if (edited.IdUlaza != 0)
                {
                    existing = await db.Ulaz
                        .FirstOrDefaultAsync(x => x.IdUlaza == edited.IdUlaza);

                    if (existing == null)
                        throw new InvalidOperationException("Ulaz više ne postoji u bazi.");

                    if (existing.BrojUlaza != _originalBrojUlaza)
                        throw new InvalidOperationException("Broj ulaza je promijenjen izvan ove stranice.");
                }

                DateTime datumPromjene = edited.Datum.Date;

                if (existing != null && existing.Datum.Date < datumPromjene)
                    datumPromjene = existing.Datum.Date;

                int brojUlaza;

                if (existing == null)
                {
                    brojUlaza = (await db.Ulaz.MaxAsync(x => (int?)x.BrojUlaza) ?? 0) + 1;

                    existing = new TblUlaz
                    {
                        BrojUlaza = brojUlaza,
                        Radnik = edited.Radnik,
                        RadnikName = edited.RadnikName
                    };

                    db.Ulaz.Add(existing);
                }
                else
                {
                    brojUlaza = existing.BrojUlaza;
                }

                existing.Datum = edited.Datum;
                existing.DatumFakture = edited.DatumFakture.Value.Date;
                existing.DatumDokumenta = edited.DatumDokumenta.Value.Date;
                existing.Dobavljac = edited.Dobavljac;
                existing.DobavljacPDVObveznik = edited.DobavljacPDVObveznik;
                existing.BrojFakture = edited.BrojFakture.Trim();
                existing.IznosFakture = UkupanIznos;
                existing.Locked = edited.Locked;

                var saved = await db.UlazStavke
                    .Where(x => x.BrojUlaza == brojUlaza)
                    .ToListAsync();

                var editedIds = StockInItems
                    .Where(x => x.RedniBroj > 0)
                    .Select(x => x.RedniBroj)
                    .ToHashSet();

                foreach (var old in saved.Where(x => !editedIds.Contains(x.RedniBroj)))
                    db.UlazStavke.Remove(old);

                foreach (var item in StockInItems)
                {
                    TblUlazStavke target;

                    if (item.RedniBroj > 0)
                    {
                        target = saved.FirstOrDefault(x => x.RedniBroj == item.RedniBroj)
                            ?? throw new InvalidOperationException($"Stavka {item.RedniBroj} više ne postoji u ovom ulazu.");
                    }
                    else
                    {
                        target = new TblUlazStavke();

                        db.UlazStavke.Add(target);
                    }

                    CopyItem(item, target, brojUlaza);
                }

                var kontrola = await db.KnjigaSankaKontrola.FirstOrDefaultAsync(x => x.Id == 1)
                    ?? throw new InvalidOperationException("Nedostaje kontrolni red Knjige šanka (Id=1).");

                if (!kontrola.DatumPromjeneStanja.HasValue ||
                    datumPromjene < kontrola.DatumPromjeneStanja.Value.Date)
                {
                    kontrola.DatumPromjeneStanja = datumPromjene;
                }

                await db.SaveChangesAsync();
                await transaction.CommitAsync();

                ulazSpremljen = true;

                int savedNumber = existing.BrojUlaza;

                edited.IdUlaza = existing.IdUlaza;
                edited.BrojUlaza = savedNumber;
                edited.IznosFakture = existing.IznosFakture;

                _savedHeader = HeaderFingerprint(edited);

                HasUnsavedChanges = false;

                await LoadStockInAsync(savedNumber);

                using (var knjigaDb = new AppDbContext())
                {
                    var knjigaService = new KnjigaSankaService(knjigaDb);

                    await knjigaService.SinhronizujDoDanasAsync();
                }

                InformationOccurred?.Invoke(this, "Ulaz je uspješno sačuvan.");
            }
            catch (Exception ex)
            {
                if (ulazSpremljen)
                    ReportError("Ulaz je sačuvan, ali sinhronizacija Knjige šanka ili ponovno učitavanje nije uspjelo.", ex);
                else
                    ReportError("Spremanje ulaza nije uspjelo. Nijedna djelimična izmjena nije potvrđena.", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private static void CopyItem(TblUlazStavke source, TblUlazStavke target, int brojUlaza)
        {
            target.BrojUlaza = brojUlaza;
            target.ObracunPDV = source.ObracunPDV;
            target.Artikl = source.Artikl;
            target.Sifra = source.Sifra;
            target.Kolicina = source.Kolicina;
            target.Cijena = source.Cijena;
            target.VrstaArtikla = source.VrstaArtikla;
            target.JedinicaMjere = source.JedinicaMjere;
            target.CijenaBezUPDV = source.CijenaBezUPDV;
            target.PoreskaStopa = source.PoreskaStopa;
            target.IznosBezUPDV = source.IznosBezUPDV;
            target.Rabat = source.Rabat;
            target.IznosUPDVa = source.IznosUPDVa;
            target.CijenaSaUPDV = source.CijenaSaUPDV;
            target.NivelacijaID = source.NivelacijaID;
        }

        // ODBACIVANJE PROMJENA

        private async Task DiscardChangesAsync()
        {
            if (SelectedStockIn == null || !CanLeaveCurrent()) return;

            int broj = SelectedStockIn.IdUlaza == 0
                ? 0
                : SelectedStockIn.BrojUlaza;

            IsBusy = true;

            try
            {
                await LoadStockInAsync(broj);
            }
            catch (Exception ex)
            {
                ReportError("Odbacivanje promjena nije uspjelo.", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ŠTAMPANJE DOKUMENATA

        private bool ValidatePrint()
        {
            if (IsBusy)
            {
                OnErrorOccurred("Sačekajte da se završi trenutna operacija.");
                return false;
            }

            if (SelectedStockIn == null)
            {
                OnErrorOccurred("Odaberite ulaz.");
                return false;
            }

            if (SelectedSupplier == null)
            {
                OnErrorOccurred("Odaberite dobavljača.");
                return false;
            }

            if (SelectedStockIn.IdUlaza == 0 || HasUnsavedChanges)
            {
                OnErrorOccurred("Prije štampanja spremite ulaz.");
                return false;
            }

            if (StockInItems.Count == 0)
            {
                OnErrorOccurred("Ulaz ne sadrži stavke.");
                return false;
            }

            if (!SelectedStockIn.DatumFakture.HasValue ||
                !SelectedStockIn.DatumDokumenta.HasValue)
            {
                OnErrorOccurred("Unesite datume fakture i izrade dokumenta, pa spremite ulaz.");
                return false;
            }

            return true;
        }

        private void PrintCurrentStockIn()
        {
            if (!ValidatePrint()) return;

            try
            {
                PrimkaPrinter.Print(StockInItems, Klijent, SelectedStockIn!, SelectedSupplier!);
            }
            catch (Exception ex)
            {
                ReportError("Štampanje primke robe nije uspjelo.", ex);
            }
        }

        private void PrintCurrentCalculation()
        {
            if (!SupportsCalculation || !ValidatePrint()) return;

            if (StockInItems.Any(s => s.ObracunPDV &&
                (!s.PoreskaStopaPostotak.HasValue || s.PoreskaStopaPostotak.Value < 0m)))
            {
                OnErrorOccurred("Provjerite poreske stope stavki ulaza.");
                return;
            }

            try
            {
                PrintKalkulacija(StockInItems, Klijent, SelectedStockIn!, SelectedSupplier!);
            }
            catch (Exception ex)
            {
                ReportError("Štampanje kalkulacije nije uspjelo.", ex);
            }
        }

        // KALKULACIJA RS, FBIH I SRBIJA

        public void PrintKalkulacija(ObservableCollection<TblUlazStavke> stavke,
            TblFirma firma, TblUlaz ulaz, TblDobavljaci dobavljac)
        {
            if (!SupportsCalculation) return;

            bool srbija = Settings.Default.Country == "Srbija";
            bool pdv = PDVKorisnik;

            string identifikacija = srbija ? "PIB" : "JIB";
            string valuta = srbija ? "RSD" : "KM";
            string naslov = srbija ? "KALKULACIJA PRODAJNE CENE" : "KALKULACIJA CIJENA";

            var doc = new FlowDocument
            {
                PageWidth = 1122,
                PageHeight = 793,
                ColumnWidth = double.PositiveInfinity,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 10,
                Foreground = Brushes.Black,
                PagePadding = new Thickness(25)
            };

            doc.Blocks.Add(new Paragraph(new Run($"{naslov} {ulaz.BrojUlaza}/{ulaz.DatumDokumenta:yyyy}"))
            {
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 15)
            });

            var header = new Table { CellSpacing = 0 };

            header.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            header.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

            var headerGroup = new TableRowGroup();
            var headerRow = new TableRow();

            header.RowGroups.Add(headerGroup);
            headerGroup.Rows.Add(headerRow);

            var firmaPar = new Paragraph();

            firmaPar.Inlines.Add(new Run(firma.NazivFirme ?? "")
            {
                FontWeight = FontWeights.Bold
            });

            firmaPar.Inlines.Add($"\n{firma.Adresa}\n{firma.Grad}");
            firmaPar.Inlines.Add($"\n{identifikacija}: {firma.JIB}");

            if (!string.IsNullOrWhiteSpace(firma.PDV))
                firmaPar.Inlines.Add($"\nPDV: {firma.PDV}");

            headerRow.Cells.Add(new TableCell(firmaPar));

            var dobavljacPar = new Paragraph();

            dobavljacPar.Inlines.Add(new Run($"Dobavljač: {dobavljac.Dobavljac}")
            {
                FontWeight = FontWeights.Bold
            });

            dobavljacPar.Inlines.Add($"\n{dobavljac.Adresa}\n{dobavljac.Mjesto}");
            dobavljacPar.Inlines.Add($"\n{identifikacija}: {dobavljac.JIB}");

            if (!string.IsNullOrWhiteSpace(dobavljac.PDV))
                dobavljacPar.Inlines.Add($"\nPDV: {dobavljac.PDV}");

            headerRow.Cells.Add(new TableCell(dobavljacPar));

            doc.Blocks.Add(header);

            var podaci = new Paragraph
            {
                Margin = new Thickness(0, 10, 0, 15)
            };

            podaci.Inlines.Add($"Datum ulaza: {ulaz.Datum:dd.MM.yyyy}\n");
            podaci.Inlines.Add($"Datum izrade: {ulaz.DatumDokumenta:dd.MM.yyyy}\n");
            podaci.Inlines.Add($"Faktura: {ulaz.BrojFakture} od {ulaz.DatumFakture:dd.MM.yyyy}\n");
            podaci.Inlines.Add($"Valuta: {valuta}");

            doc.Blocks.Add(podaci);

            var table = new Table { CellSpacing = 0 };

            string[] kolone;
            double[] sirine;

            if (srbija)
            {
                kolone = new[]
                {
                    "R.br.",
                    "Naziv robe",
                    "JM",
                    "Količina",
                    "Nabavna cena po JM",
                    "Vrednost nabavljene robe",
                    "Zavisni troškovi",
                    "Iznos razlike u ceni",
                    pdv ? "Prodajna vrednost bez PDV-a" : "Prodajna vrednost",
                    "Stopa PDV-a",
                    "Iznos PDV-a",
                    pdv ? "Prodajna vrednost sa PDV-om" : "Ukupna prodajna vrednost",
                    "Prodajna cena po JM"
                };

                sirine = new double[]
                {
                    35, 180, 40, 55, 85, 85, 65,
                    85, 85, 55, 65, 90, 85
                };
            }
            else
            {
                kolone = new[]
                {
                    "R.br.",
                    "Naziv artikla",
                    "JM",
                    "Količina",
                    pdv ? "Fakturna cijena bez PDV-a" : "Fakturna cijena",
                    pdv ? "Fakturna vrijednost bez PDV-a" : "Fakturna vrijednost",
                    "Rabat %",
                    "Zavisni troškovi",
                    pdv ? "Nabavna cijena bez PDV-a" : "Nabavna cijena",
                    pdv ? "Nabavna vrijednost bez PDV-a" : "Nabavna vrijednost",
                    "Stopa razlike u cijeni %",
                    "Iznos razlike u cijeni",
                    pdv ? "Prodajna vrijednost bez PDV-a" : "Prodajna vrijednost",
                    "Stopa PDV-a",
                    "Iznos PDV-a",
                    pdv ? "Maloprodajna vrijednost sa PDV-om" : "Maloprodajna vrijednost",
                    pdv ? "Maloprodajna cijena sa PDV-om" : "Maloprodajna cijena"
                };

                sirine = new double[]
                {
                    30, 155, 35, 45, 65, 65, 45, 55, 65,
                    65, 55, 65, 65, 50, 55, 75, 75
                };
            }

            foreach (double sirina in sirine)
                table.Columns.Add(new TableColumn
                {
                    Width = new GridLength(sirina)
                });

            doc.Blocks.Add(table);

            var tableHeaderGroup = new TableRowGroup();
            var tableHeaderRow = new TableRow();

            table.RowGroups.Add(tableHeaderGroup);
            tableHeaderGroup.Rows.Add(tableHeaderRow);

            foreach (string kolona in kolone)
            {
                var cell = CreateCell(kolona, TextAlignment.Center, true);

                cell.Background = Brushes.Gainsboro;

                tableHeaderRow.Cells.Add(cell);
            }

            var bodyGroup = new TableRowGroup();

            table.RowGroups.Add(bodyGroup);

            void AddRow(string[] values, bool bold = false)
            {
                var row = new TableRow();

                for (int i = 0; i < values.Length; i++)
                {
                    TextAlignment alignment = i == 1
                        ? TextAlignment.Left
                        : i == 0 || i == 2
                            ? TextAlignment.Center
                            : TextAlignment.Right;

                    row.Cells.Add(CreateCell(values[i], alignment, bold));
                }

                bodyGroup.Rows.Add(row);
            }

            IEnumerable<TblUlazStavke> redoslijed = srbija && pdv
                ? stavke.OrderBy(x => x.PoreskaStopaPostotak ?? 0m)
                : stavke;

            int index = 1;

            foreach (var s in redoslijed)
            {
                string stopaPDV = pdv
                    ? s.PoreskaStopaPostotak?.ToString("0.##") ?? ""
                    : "";

                string iznosPDV = pdv ? s.IznosIPDV.ToString("N2") : "";

                if (srbija)
                {
                    AddRow(new[]
                    {
                        index.ToString(),
                        s.Artikl ?? "",
                        s.JedinicaMjereName ?? "",
                        s.Kolicina.ToString("0.####"),
                        s.NabavnaCijenaBezPDV.ToString("0.00##"),
                        s.NabavnaVrijednostBezPDV.ToString("N2"),
                        "0,00",
                        s.RazlikaCijBezPDV.ToString("N2"),
                        s.ProdajnaVrijBezIPDV.ToString("N2"),
                        stopaPDV,
                        iznosPDV,
                        s.MPVrijednost.ToString("N2"),
                        (s.Cijena ?? s.CijenaBezUPDV).ToString("0.00##")
                    });
                }
                else
                {
                    AddRow(new[]
                    {
                        index.ToString(),
                        s.Artikl ?? "",
                        s.JedinicaMjereName ?? "",
                        s.Kolicina.ToString("0.####"),
                        s.CijenaBezUPDV.ToString("0.00##"),
                        s.FakVrBezPDV.ToString("N2"),
                        s.Rabat.ToString("0.##"),
                        "0,00",
                        s.NabavnaCijenaBezPDV.ToString("0.00##"),
                        s.NabavnaVrijednostBezPDV.ToString("N2"),
                        s.MarzaPostotak.ToString("N2"),
                        s.RazlikaCijBezPDV.ToString("N2"),
                        s.ProdajnaVrijBezIPDV.ToString("N2"),
                        stopaPDV,
                        iznosPDV,
                        s.MPVrijednost.ToString("N2"),
                        (s.Cijena ?? s.CijenaBezUPDV).ToString("0.00##")
                    });
                }

                index++;
            }

            if (srbija && pdv)
            {
                foreach (var grupa in stavke
                    .GroupBy(x => x.PoreskaStopaPostotak ?? 0m)
                    .OrderBy(x => x.Key))
                {
                    AddRow(new[]
                    {
                        "",
                        $"PDV {grupa.Key:0.##}%",
                        "",
                        "",
                        "",
                        grupa.Sum(x => x.NabavnaVrijednostBezPDV).ToString("N2"),
                        "",
                        grupa.Sum(x => x.RazlikaCijBezPDV).ToString("N2"),
                        grupa.Sum(x => x.ProdajnaVrijBezIPDV).ToString("N2"),
                        grupa.Key.ToString("0.##"),
                        grupa.Sum(x => x.IznosIPDV).ToString("N2"),
                        grupa.Sum(x => x.MPVrijednost).ToString("N2"),
                        ""
                    }, true);
                }
            }

            decimal sumFakturna = stavke.Sum(x => x.FakVrBezPDV);
            decimal sumNabavna = stavke.Sum(x => x.NabavnaVrijednostBezPDV);
            decimal sumRazlika = stavke.Sum(x => x.RazlikaCijBezPDV);
            decimal sumProdajna = stavke.Sum(x => x.ProdajnaVrijBezIPDV);
            decimal sumPDV = stavke.Sum(x => x.IznosIPDV);
            decimal sumMP = stavke.Sum(x => x.MPVrijednost);

            if (srbija)
            {
                AddRow(new[]
                {
                    "", "UKUPNO", "", "", "",
                    sumNabavna.ToString("N2"),
                    "0,00",
                    sumRazlika.ToString("N2"),
                    sumProdajna.ToString("N2"),
                    "",
                    pdv ? sumPDV.ToString("N2") : "",
                    sumMP.ToString("N2"),
                    ""
                }, true);
            }
            else
            {
                AddRow(new[]
                {
                    "", "UKUPNO", "", "", "",
                    sumFakturna.ToString("N2"),
                    "",
                    "0,00",
                    "",
                    sumNabavna.ToString("N2"),
                    "",
                    sumRazlika.ToString("N2"),
                    sumProdajna.ToString("N2"),
                    "",
                    pdv ? sumPDV.ToString("N2") : "",
                    sumMP.ToString("N2"),
                    ""
                }, true);
            }

            var footer = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 35, 0, 0)
            };

            footer.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            footer.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

            var footerGroup = new TableRowGroup();
            var footerRow = new TableRow();

            footer.RowGroups.Add(footerGroup);
            footerGroup.Rows.Add(footerRow);

            footerRow.Cells.Add(new TableCell(new Paragraph(new Run(
                $"Kalkulaciju sačinio:\n{ulaz.RadnikName}\n\n________________________"))
            {
                TextAlignment = TextAlignment.Center
            }));

            footerRow.Cells.Add(new TableCell(new Paragraph(new Run(
                "Kontrolisao / odobrio:\n\nM.P.\n________________________"))
            {
                TextAlignment = TextAlignment.Center
            }));

            doc.Blocks.Add(footer);

            var printDlg = new PrintDialog();

            using LocalPrintServer server = new LocalPrintServer();

            PrintQueue? defaultQueue = server.DefaultPrintQueue;

            defaultQueue?.Refresh();

            if (defaultQueue == null || defaultQueue.IsNotAvailable || defaultQueue.IsOffline)
            {
                var pdfPrinter = server.GetPrintQueues()
                    .FirstOrDefault(p => p.FullName.Contains("Microsoft Print to PDF"));

                if (pdfPrinter != null)
                    printDlg.PrintQueue = pdfPrinter;
            }
            else
            {
                printDlg.PrintQueue = defaultQueue;
            }

            if (printDlg.PrintTicket != null)
                printDlg.PrintTicket.PageOrientation = PageOrientation.Landscape;

            if (printDlg.ShowDialog() != true)
                return;

            if (printDlg.PrintableAreaWidth > 0)
                doc.PageWidth = Math.Min(doc.PageWidth, printDlg.PrintableAreaWidth);

            if (printDlg.PrintableAreaHeight > 0)
                doc.PageHeight = Math.Min(doc.PageHeight, printDlg.PrintableAreaHeight);

            double raspolozivaSirina = doc.PageWidth - doc.PagePadding.Left - doc.PagePadding.Right;
            double faktor = raspolozivaSirina / sirine.Sum();

            for (int i = 0; i < sirine.Length; i++)
                table.Columns[i].Width = new GridLength(sirine[i] * faktor);

            printDlg.PrintDocument(
                ((IDocumentPaginatorSource)doc).DocumentPaginator,
                naslov);
        }

        private static TableCell CreateCell(string text, TextAlignment alignment, bool bold = false)
        {
            return new TableCell(new Paragraph(new Run(text))
            {
                Margin = new Thickness(0)
            })
            {
                TextAlignment = alignment,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Padding = new Thickness(3),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(0.5)
            };
        }

        // OBAVJEŠTENJA I KOMANDE

        private void ReportError(string message, Exception ex)
        {
            Debug.WriteLine(ex);

            OnErrorOccurred(message + Environment.NewLine + ex.Message);
        }

        protected virtual void OnErrorOccurred(string? message) =>
            ErrorOccurred?.Invoke(this, message);

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private void NotifyCommands()
        {
            AddNewStockInCommand.NotifyCanExecuteChanged();
            SaveStockInCommand.NotifyCanExecuteChanged();
            DeleteArticleCommand.NotifyCanExecuteChanged();
            FirstStockInCommand.NotifyCanExecuteChanged();
            PreviousStockInCommand.NotifyCanExecuteChanged();
            NextStockInCommand.NotifyCanExecuteChanged();
            LastStockInCommand.NotifyCanExecuteChanged();
            AddArticleCommand.NotifyCanExecuteChanged();
            EditStockInItemCommand.NotifyCanExecuteChanged();
            PrintStockInCommand.NotifyCanExecuteChanged();
            PrintCalculationCommand.NotifyCanExecuteChanged();
            DiscardChangesCommand.NotifyCanExecuteChanged();
        }
    }
}