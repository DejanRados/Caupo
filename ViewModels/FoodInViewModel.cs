using Caupo.Data;
using Caupo.Helpers;
using Caupo.Properties;
using Caupo.Services;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using static Caupo.Data.DatabaseTables;
using SearchSuggestion = Caupo.UserControls.SearchSuggestion;

namespace Caupo.ViewModels
{
    public class FoodInViewModel : INotifyPropertyChanged
    {
        // STANJE I PODACI

        private TblUlazRepromaterijal? _selectedStockIn;
        private TblUlazRepromaterijalStavka? _selectedStockInItem;
        private TblRepromaterijal? _selectedArticle;
        private string? _searchText, _searchArticleText, _savedHeader;
        private bool _dirty, _isBusy, _initialized;
        private int _originalBrojUlaza;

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

                SelectedStockIn.Dobavljac = id;

                OnPropertyChanged();
                OnPropertyChanged(nameof(HasUnsavedChanges));
                NotifyCommands();
            }
        }

        public ObservableCollection<TblDobavljaci> Suppliers { get; } = new();
        public ObservableCollection<TblUlazRepromaterijal> StockIn { get; } = new();
        public ObservableCollection<TblUlazRepromaterijal> StockInFilter { get; } = new();
        public ObservableCollection<TblUlazRepromaterijalStavka> StockInItems { get; } = new();
        public ObservableCollection<TblRepromaterijal> Artikli { get; } = new();
        public ObservableCollection<TblRepromaterijal> ArtikliFilter { get; } = new();

        public IEnumerable<SearchSuggestion> SearchSuggestions =>
            StockInFilter.Select(x => new SearchSuggestion
            {
                Title = Suppliers.FirstOrDefault(s =>
                    s.IdDobavljaca.ToString() == x.Dobavljac)?.Dobavljac ?? string.Empty,
                Subtitle = x.BrojUlaza.ToString(),
                Detail = x.Datum.ToString("dd.MM.yyyy"),
                Item = x
            });

        public TblUlazRepromaterijal? SelectedStockIn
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

        public TblUlazRepromaterijalStavka? SelectedStockInItem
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

        public TblRepromaterijal? SelectedArticle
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
            get => _dirty || (SelectedStockIn != null && _savedHeader != null &&
                HeaderFingerprint(SelectedStockIn) != _savedHeader);

            set
            {
                _dirty = value;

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

        public decimal IznosRacuna => StockInItems.Sum(x => x.NabavnaVrijednost);

        public decimal EnteredPrice { get; set; }
        public decimal EnteredQuantity { get; set; }
        public decimal EnteredDiscount { get; set; }
        public string? ImagePathPrintButton { get; set; }

        // KOMANDE I DIJALOZI

        public IAsyncRelayCommand AddNewStockInCommand { get; }
        public IAsyncRelayCommand SaveStockInCommand { get; }
        public IRelayCommand<TblUlazRepromaterijalStavka> DeleteArticleCommand { get; }
        public IAsyncRelayCommand FirstStockInCommand { get; }
        public IAsyncRelayCommand PreviousStockInCommand { get; }
        public IAsyncRelayCommand NextStockInCommand { get; }
        public IAsyncRelayCommand LastStockInCommand { get; }
        public IRelayCommand AddArticleCommand { get; }
        public IRelayCommand EditStockInItemCommand { get; }
        public IRelayCommand PrintStockInCommand { get; }
        public IAsyncRelayCommand DiscardChangesCommand { get; }

        public event Func<string, bool>? ShowDeletePopupRequested;
        public event Func<string, bool>? ConfirmDiscardRequested;
        public event Func<TblRepromaterijal, (bool Accepted, decimal Price, decimal Quantity, decimal Discount)>? AddArticleRequested;
        public event Func<TblUlazRepromaterijalStavka, (bool Accepted, decimal Price, decimal Quantity, decimal Discount)>? EditItemRequested;
        public event EventHandler<string?>? ErrorOccurred;
        public event EventHandler<string?>? InformationOccurred;
        public event PropertyChangedEventHandler? PropertyChanged;

        public FoodInViewModel()
        {
            AddNewStockInCommand = new AsyncRelayCommand(AddNewStockInAsync, () => !IsBusy);
            SaveStockInCommand = new AsyncRelayCommand(SaveSelectedStockInAsync, () => CanEdit);
            DeleteArticleCommand = new RelayCommand<TblUlazRepromaterijalStavka>(x => DeleteStockInItem(x), x => x != null && CanEdit);

            FirstStockInCommand = new AsyncRelayCommand(() => NavigateToEndAsync(false), () => !IsBusy && StockInFilter.Count > 0);
            PreviousStockInCommand = new AsyncRelayCommand(() => NavigateAsync(-1), () => !IsBusy);
            NextStockInCommand = new AsyncRelayCommand(() => NavigateAsync(1), () => !IsBusy);
            LastStockInCommand = new AsyncRelayCommand(() => NavigateToEndAsync(true), () => !IsBusy && StockInFilter.Count > 0);

            AddArticleCommand = new RelayCommand(RequestAddArticle, () => CanEdit && SelectedArticle != null);
            EditStockInItemCommand = new RelayCommand(RequestEditItem, () => CanEdit && SelectedStockInItem != null);

            PrintStockInCommand = new RelayCommand(PrintCurrentStockIn);

            DiscardChangesCommand = new AsyncRelayCommand(DiscardChangesAsync, () => HasUnsavedChanges && !IsBusy);

            StockInItems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IznosRacuna));
        }

        private static string HeaderFingerprint(TblUlazRepromaterijal x) =>
            string.Join("|", x.Datum.Ticks, x.DatumFakture?.Ticks,
                x.DatumDokumenta?.Ticks, x.Dobavljac, x.BrojFakture, x.Locked);

        private bool CanLeaveCurrent() => !HasUnsavedChanges ||
            (ConfirmDiscardRequested?.Invoke("Postoje nespremljene promjene. Odbaciti ih?") ?? false);

        // INICIJALIZACIJA I UČITAVANJE

        public async Task Start()
        {
            await LoadArticlesAsync();
            await LoadSuppliersAsync();
            LoadFirma();

            _initialized = true;
        }

        public async Task InitializeAsync(int brojUlaza = 0)
        {
            if (IsBusy) return;

            IsBusy = true;

            try
            {
                if (!_initialized)
                    await Start();

                await LoadStockInCoreAsync(brojUlaza);
            }
            catch (Exception ex)
            {
                ReportError("Učitavanje ulaza repromaterijala nije uspjelo.", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public Task LoadStockInAsync(int brojulaza) => InitializeAsync(brojulaza);

        private void LoadFirma()
        {
            Klijent = new TblFirma
            {
                NazivFirme = Settings.Default.Firma,
                Adresa = Settings.Default.Adresa,
                Grad = Settings.Default.Mjesto,
                JIB = Settings.Default.JIB,
                PDV = Settings.Default.PDV,
                ZiroRacun = Settings.Default.ZR,
                Telefon = Settings.Default.Telefon,
                Email = Settings.Default.Email,
                KontaktOsoba = Settings.Default.KontaktOsoba,
                PostanskiBroj = Settings.Default.PostanskiBroj
            };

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

            var rows = await db.Repromaterijal.AsNoTracking()
                .OrderBy(x => x.Repromaterijal)
                .ToListAsync();

            Artikli.Clear();

            foreach (var row in rows)
                Artikli.Add(row);

            FilterArticleItems(SearchArticleText);

            SelectedArticle = ArtikliFilter.FirstOrDefault();
        }

        private async Task LoadStockInCoreAsync(int brojulaza)
        {
            using var db = new AppDbContext();

            var rows = await db.UlazRepromaterijal.AsNoTracking()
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

        public async Task LoadStockInItems(TblUlazRepromaterijal? selectedulaz)
        {
            StockInItems.Clear();
            SelectedStockInItem = null;

            if (selectedulaz == null) return;

            using var db = new AppDbContext();

            var rows = await db.UlazRepromaterijalStavka.AsNoTracking()
                .Where(x => x.BrojUlaza == selectedulaz.BrojUlaza)
                .OrderBy(x => x.RedniBroj)
                .ToListAsync();

            foreach (var row in rows)
                StockInItems.Add(row);

            OnPropertyChanged(nameof(IznosRacuna));
        }

        // ODABIR I NAVIGACIJA

        public async Task SelectStockInAsync(TblUlazRepromaterijal? ulaz)
        {
            if (IsBusy || ReferenceEquals(SelectedStockIn, ulaz)) return;
            if (!CanLeaveCurrent()) return;

            int broj = ulaz?.BrojUlaza ?? 0;

            IsBusy = true;

            try
            {
                await LoadStockInCoreAsync(broj);
            }
            catch (Exception ex)
            {
                ReportError("Odabir ulaza nije uspio.", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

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
                Suppliers.Any(s => s.IdDobavljaca.ToString() == x.Dobavljac &&
                    (s.Dobavljac?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)))
                .ToList();

            StockInFilter.Clear();

            foreach (var row in rows)
                StockInFilter.Add(row);

            OnPropertyChanged(nameof(SearchSuggestions));

            FirstStockInCommand.NotifyCanExecuteChanged();
            LastStockInCommand.NotifyCanExecuteChanged();
        }

        public void FilterArticleItems(string? searcharticletext)
        {
            string q = (searcharticletext ?? string.Empty).Trim();

            var rows = Artikli.Where(x =>
                string.IsNullOrEmpty(q) ||
                (x.Repromaterijal?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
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

                int broj = (await db.UlazRepromaterijal.MaxAsync(x => (int?)x.BrojUlaza) ?? 0) + 1;

                await LoadStockInCoreAsync(0);

                var row = new TblUlazRepromaterijal
                {
                    BrojUlaza = broj,
                    Datum = DateTime.Now,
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
                ReportError("Kreiranje ulaza nije uspjelo.", ex);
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

        public void ProcessArticle()
        {
            if (SelectedArticle != null)
                AddArticle(SelectedArticle, EnteredPrice, EnteredQuantity, EnteredDiscount);
        }

        public Task UpdateStockInItem()
        {
            if (SelectedStockInItem != null)
                UpdateStockInItem(SelectedStockInItem, EnteredPrice, EnteredQuantity, EnteredDiscount);

            return Task.CompletedTask;
        }

        public void AddArticle(TblRepromaterijal article, decimal price, decimal quantity, decimal discount)
        {
            if (!CanEdit || !ValidateItem(price, quantity, discount)) return;

            var row = new TblUlazRepromaterijalStavka
            {
                BrojUlaza = SelectedStockIn!.BrojUlaza,
                Artikl = article.Repromaterijal,
                Cijena = article.PlanskaCijena,
                JedinicaMjere = article.JedinicaMjere
            };

            ApplyItemValues(row, price, quantity, discount);

            StockInItems.Add(row);

            HasUnsavedChanges = true;
        }

        public void UpdateStockInItem(TblUlazRepromaterijalStavka row, decimal price, decimal quantity, decimal discount)
        {
            if (!CanEdit || !StockInItems.Contains(row) ||
                !ValidateItem(price, quantity, discount))
                return;

            ApplyItemValues(row, price, quantity, discount);

            CollectionViewSource.GetDefaultView(StockInItems).Refresh();

            OnPropertyChanged(nameof(IznosRacuna));

            HasUnsavedChanges = true;
        }

        private static void ApplyItemValues(TblUlazRepromaterijalStavka row, decimal price, decimal quantity, decimal discount)
        {
            row.Kolicina = quantity;
            row.Rabat = discount;
            row.CijenaSaUPDV = price;

            row.CijenaBezUPDV = 0m;
            row.IznosBezUPDV = 0m;
            row.IznosUPDVa = 0m;
            row.PoreskaStopa = null;
        }

        private bool ValidateItem(decimal price, decimal quantity, decimal discount)
        {
            if (price >= 0m && quantity > 0m && discount >= 0m && discount <= 100m)
                return true;

            OnErrorOccurred("Količina mora biti pozitivna, cijena nenegativna, a rabat između 0 i 100%.");

            return false;
        }

        private void DeleteStockInItem(TblUlazRepromaterijalStavka? row)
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

            if (StockInItems.Count == 0)
            {
                OnErrorOccurred("Ulaz ne sadrži stavke.");
                return;
            }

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

            if (StockInItems.Any(x => x.Kolicina <= 0m))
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

                TblUlazRepromaterijal? existing = null;

                if (edited.IdUlaza != 0)
                {
                    existing = await db.UlazRepromaterijal
                        .FirstOrDefaultAsync(x => x.IdUlaza == edited.IdUlaza);

                    if (existing == null)
                        throw new InvalidOperationException("Ulaz više ne postoji u bazi.");

                    if (existing.BrojUlaza != _originalBrojUlaza)
                        throw new InvalidOperationException("Broj ulaza je promijenjen izvan ove stranice.");
                }

                DateTime? prethodniDatum = existing?.Datum.Date;

                int broj;

                if (existing == null)
                {
                    broj = (await db.UlazRepromaterijal.MaxAsync(x => (int?)x.BrojUlaza) ?? 0) + 1;

                    existing = new TblUlazRepromaterijal
                    {
                        BrojUlaza = broj,
                        Radnik = edited.Radnik,
                        RadnikName = edited.RadnikName
                    };

                    db.UlazRepromaterijal.Add(existing);
                }
                else
                {
                    broj = existing.BrojUlaza;
                }

                existing.Datum = edited.Datum;
                existing.DatumFakture = edited.DatumFakture.Value.Date;
                existing.DatumDokumenta = edited.DatumDokumenta.Value.Date;
                existing.Dobavljac = edited.Dobavljac;
                existing.BrojFakture = edited.BrojFakture.Trim();
                existing.Locked = edited.Locked;

                var saved = await db.UlazRepromaterijalStavka
                    .Where(x => x.BrojUlaza == broj)
                    .ToListAsync();

                var editedIds = StockInItems.Where(x => x.RedniBroj > 0)
                    .Select(x => x.RedniBroj)
                    .ToHashSet();

                foreach (var old in saved.Where(x => !editedIds.Contains(x.RedniBroj)))
                    db.UlazRepromaterijalStavka.Remove(old);

                foreach (var item in StockInItems)
                {
                    TblUlazRepromaterijalStavka target;

                    if (item.RedniBroj > 0)
                    {
                        target = saved.FirstOrDefault(x => x.RedniBroj == item.RedniBroj)
                            ?? throw new InvalidOperationException($"Stavka {item.RedniBroj} više ne postoji.");
                    }
                    else
                    {
                        target = new TblUlazRepromaterijalStavka();
                        db.UlazRepromaterijalStavka.Add(target);
                    }

                    target.BrojUlaza = broj;
                    target.Artikl = item.Artikl;
                    target.Kolicina = item.Kolicina;
                    target.Cijena = item.Cijena;
                    target.JedinicaMjere = item.JedinicaMjere;
                    target.CijenaBezUPDV = item.CijenaBezUPDV;
                    target.PoreskaStopa = item.PoreskaStopa;
                    target.IznosBezUPDV = item.IznosBezUPDV;
                    target.Rabat = item.Rabat;
                    target.IznosUPDVa = item.IznosUPDVa;
                    target.CijenaSaUPDV = item.CijenaSaUPDV;
                }

                DateTime datumPromjene = edited.Datum.Date;

                if (prethodniDatum.HasValue && prethodniDatum.Value < datumPromjene)
                    datumPromjene = prethodniDatum.Value;

                var kontrola = await db.KnjigaKuhinjeKontrola.FirstOrDefaultAsync(x => x.Id == 1)
                    ?? throw new InvalidOperationException("Nedostaje kontrolni red Knjige kuhinje (Id=1).");

                if (!kontrola.DatumPromjeneStanja.HasValue ||
                    datumPromjene < kontrola.DatumPromjeneStanja.Value.Date)
                {
                    kontrola.DatumPromjeneStanja = datumPromjene;
                }

                await db.SaveChangesAsync();
                await transaction.CommitAsync();

                ulazSpremljen = true;
                HasUnsavedChanges = false;

                using (var knjigaDb = new AppDbContext())
                {
                    var knjigaService = new KnjigaKuhinjeService(knjigaDb);
                    await knjigaService.SinhronizujDoDanasAsync();
                }

                await LoadStockInCoreAsync(broj);

                InformationOccurred?.Invoke(this, "Ulaz repromaterijala je uspješno sačuvan.");
            }
            catch (Exception ex)
            {
                if (ulazSpremljen)
                    ReportError("Ulaz repromaterijala je sačuvan, ali sinhronizacija Knjige kuhinje ili ponovno učitavanje nije uspjelo.", ex);
                else
                    ReportError("Spremanje ulaza repromaterijala nije uspjelo. Transakcija nije potvrđena.", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ODBACIVANJE PROMJENA

        private async Task DiscardChangesAsync()
        {
            if (SelectedStockIn == null || !CanLeaveCurrent()) return;

            int broj = SelectedStockIn.IdUlaza == 0 ? 0 : SelectedStockIn.BrojUlaza;

            IsBusy = true;

            try
            {
                await LoadStockInCoreAsync(broj);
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

        // ŠTAMPANJE PRIMKE REPROMATERIJALA

        private void PrintCurrentStockIn()
        {
            if (IsBusy)
            {
                OnErrorOccurred("Sačekajte da se završi trenutna operacija.");
                return;
            }

            if (SelectedStockIn == null)
            {
                OnErrorOccurred("Odaberite ulaz.");
                return;
            }

            if (SelectedSupplier == null)
            {
                OnErrorOccurred("Odaberite dobavljača.");
                return;
            }

            if (SelectedStockIn.IdUlaza == 0 || HasUnsavedChanges)
            {
                OnErrorOccurred("Prije štampanja spremite ulaz.");
                return;
            }

            if (StockInItems.Count == 0)
            {
                OnErrorOccurred("Ulaz ne sadrži stavke.");
                return;
            }

            if (!SelectedStockIn.DatumFakture.HasValue || !SelectedStockIn.DatumDokumenta.HasValue)
            {
                OnErrorOccurred("Unesite datume fakture i izrade dokumenta, pa spremite ulaz.");
                return;
            }

            try
            {
                PrimkaPrinter.Print(StockInItems, Klijent, SelectedStockIn, SelectedSupplier);
            }
            catch (Exception ex)
            {
                ReportError("Štampanje primke repromaterijala nije uspjelo.", ex);
            }
        }

        // OBAVJEŠTENJA I KOMANDE

        private void ReportError(string message, Exception ex)
        {
            Debug.WriteLine(ex);

            OnErrorOccurred(message + Environment.NewLine + ex.Message);
        }

        protected virtual void OnErrorOccurred(string? message) => ErrorOccurred?.Invoke(this, message);

        protected virtual void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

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
            DiscardChangesCommand.NotifyCanExecuteChanged();
        }
    }
}