using Caupo.Data;
using Caupo.Properties;
using Caupo.Views;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using SearchSuggestion = Caupo.UserControls.SearchSuggestion;
using static Caupo.Data.DatabaseTables;

namespace Caupo.ViewModels
{
    public class SuppliersViewModel : INotifyPropertyChanged
    {
        public class StockInList
        {
            public int BrojUlaza { get; set; }
            public DateTime Datum { get; set; }
            public string Tip { get; set; } = string.Empty;
            public string BrojFakture { get; set; } = string.Empty;
            public string Radnik { get; set; } = string.Empty;
            public string RadnikName { get; set; } = string.Empty;
            public decimal Vrijednost { get; set; }
        }

        public ObservableCollection<TblDobavljaci> Suppliers { get; set; } = new();
        public ObservableCollection<StockInList> StockIn { get; set; } = new();

        public decimal IznosRacuna => StockIn.Sum(x => x.Vrijednost);

        private StockInList? _selectedStockIn;

        public StockInList? SelectedStockIn
        {
            get => _selectedStockIn;
            set
            {
                if (_selectedStockIn == value) return;

                _selectedStockIn = value;
                OnPropertyChanged();
            }
        }

        private TblDobavljaci? _selectedSupplier;

        public TblDobavljaci? SelectedSupplier
        {
            get => _selectedSupplier;
            set
            {
                if (_selectedSupplier == value) return;

                _selectedSupplier = value;
                OnPropertyChanged();

                (EditCommand as RelayCommand)?.NotifyCanExecuteChanged();
                (DeleteCommand as RelayCommand)?.NotifyCanExecuteChanged();

                _ = LoadStockInSupplier(value);
            }
        }

        private TblFirma? _firma;

        public TblFirma? Firma
        {
            get => _firma;
            set
            {
                _firma = value;
                OnPropertyChanged();
            }
        }

        public string? _searchText;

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

        private TblDobavljaci? _newSupplier;

        public TblDobavljaci? NewSupplier
        {
            get => _newSupplier;
            set
            {
                _newSupplier = value;
                OnPropertyChanged();
            }
        }

        private bool _isSuggestionsOpen;

        public bool IsSuggestionsOpen
        {
            get => _isSuggestionsOpen;
            set
            {
                _isSuggestionsOpen = value;
                OnPropertyChanged();
            }
        }

        public ICommand FirstSupplierCommand { get; }
        public ICommand PreviousSupplierCommand { get; }
        public ICommand NextSupplierCommand { get; }
        public ICommand LastSupplierCommand { get; }

        public ICommand AddCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand DeleteCommand { get; }

        public ICollectionView SuppliersFilter { get; private set; }

        private List<TblDobavljaci> FilteredSuppliers => SuppliersFilter.Cast<TblDobavljaci>().ToList();

        public IEnumerable<SearchSuggestion> SearchSuggestions =>
            SuppliersFilter.Cast<TblDobavljaci>().Select(supplier => new SearchSuggestion
            {
                Title = supplier.Dobavljac ?? string.Empty,
                Subtitle = supplier.Mjesto ?? string.Empty,
                Detail = supplier.JIB ?? string.Empty,
                Item = supplier
            });

        public event Func<TblDobavljaci?, TblDobavljaci?>? OpenSupplierPopupRequested;
        public event EventHandler<string?>? ErrorOccurred;
        public event PropertyChangedEventHandler? PropertyChanged;

        public SuppliersViewModel()
        {
            SuppliersFilter = CollectionViewSource.GetDefaultView(Suppliers);

            FirstSupplierCommand = new RelayCommand(() => NavigateSupplier(0));
            PreviousSupplierCommand = new RelayCommand(() => NavigateSupplierRelative(-1));
            NextSupplierCommand = new RelayCommand(() => NavigateSupplierRelative(1));
            LastSupplierCommand = new RelayCommand(() => NavigateSupplier(FilteredSuppliers.Count - 1));

            AddCommand = new RelayCommand(AddDobavljac);
            EditCommand = new RelayCommand(EditDobavljac, () => SelectedSupplier != null);
            DeleteCommand = new RelayCommand(DeleteDobavljac, () => SelectedSupplier != null);

            Start();
        }

        private async void Start()
        {
            LoadFirma();
            await LoadSuppliersAsync();
        }

        private void NavigateSupplier(int index)
        {
            var items = FilteredSuppliers;

            if (index < 0 || index >= items.Count) return;

            SelectedSupplier = items[index];
        }

        private void NavigateSupplierRelative(int step)
        {
            var items = FilteredSuppliers;

            if (items.Count == 0) return;

            int index = SelectedSupplier == null ? -1 : items.IndexOf(SelectedSupplier);

            if (index < 0)
                index = step > 0 ? -1 : items.Count;

            NavigateSupplier(index + step);
        }

        // DODAVANJE

        private async void AddDobavljac()
        {
            var novi = OpenSupplierPopupRequested?.Invoke(null);

            if (novi == null) return;

            try
            {
                using var db = new AppDbContext();

                await db.Dobavljaci.AddAsync(novi);
                await db.SaveChangesAsync();

                Suppliers.Add(novi);

                SelectedSupplier = novi;
                NewSupplier = novi;
            }
            catch (Exception ex)
            {
                ShowError("Dodavanje dobavljača nije uspjelo.", ex);
            }
        }

        // UREĐIVANJE

        private async void EditDobavljac()
        {
            if (SelectedSupplier == null) return;

            var editovani = OpenSupplierPopupRequested?.Invoke(SelectedSupplier);

            if (editovani == null) return;

            try
            {
                using var db = new AppDbContext();

                db.Dobavljaci.Update(editovani);
                await db.SaveChangesAsync();

                var item = Suppliers.FirstOrDefault(x =>
                    x.IdDobavljaca == editovani.IdDobavljaca);

                if (item != null)
                    Suppliers[Suppliers.IndexOf(item)] = editovani;

                SelectedSupplier = editovani;

                SuppliersFilter.Refresh();
                OnPropertyChanged(nameof(SearchSuggestions));
            }
            catch (Exception ex)
            {
                ShowError("Izmjena dobavljača nije uspjela.", ex);
            }
        }

        // BRISANJE

        private async void DeleteDobavljac()
        {
            var selected = SelectedSupplier;

            if (selected == null) return;

            try
            {
                using var db = new AppDbContext();

                string id = selected.IdDobavljaca.ToString();

                bool imaUlaza =
                    await db.Ulaz.AnyAsync(x => x.Dobavljac == id) ||
                    await db.UlazRepromaterijal.AnyAsync(x => x.Dobavljac == id);

                if (imaUlaza)
                {
                    ShowMessage("Brisanje nije dozvoljeno",
                        $"Dobavljač {selected.Dobavljac} se ne može obrisati jer postoje ulazi povezani s njim.");

                    return;
                }

                var popup = new YesNoPopup
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };

                popup.MessageTitle.Text = "POTVRDA BRISANJA";
                popup.MessageText.Text =
                    $"Da li ste sigurni da želite brisati dobavljača\n{selected.Dobavljac}?";

                popup.ShowDialog();

                if (popup.Kliknuo != "Da") return;

                var entity = await db.Dobavljaci.FirstOrDefaultAsync(x =>
                    x.IdDobavljaca == selected.IdDobavljaca);

                if (entity == null) return;

                db.Dobavljaci.Remove(entity);
                await db.SaveChangesAsync();

                var item = Suppliers.FirstOrDefault(x =>
                    x.IdDobavljaca == selected.IdDobavljaca);

                if (item != null)
                    Suppliers.Remove(item);

                SelectedSupplier = Suppliers.FirstOrDefault();

                OnPropertyChanged(nameof(SearchSuggestions));
            }
            catch (Exception ex)
            {
                ShowError("Brisanje dobavljača nije uspjelo.", ex);
            }
        }

        // ULAZI DOBAVLJAČA

        public async Task LoadStockInSupplier(TblDobavljaci? selected)
        {
            StockIn.Clear();
            SelectedStockIn = null;

            OnPropertyChanged(nameof(IznosRacuna));

            if (selected == null) return;

            try
            {
                using var db = new AppDbContext();

                string id = selected.IdDobavljaca.ToString();

                var pica = await db.Ulaz.AsNoTracking()
                    .Where(x => x.Dobavljac == id)
                    .Select(p => new StockInList
                    {
                        BrojUlaza = p.BrojUlaza,
                        Datum = p.Datum,
                        Tip = "Piće",
                        BrojFakture = p.BrojFakture ?? string.Empty,
                        Radnik = p.Radnik ?? string.Empty,
                        Vrijednost = p.IznosFakture,
                        RadnikName = db.Radnici
                            .Where(r => r.IdRadnika.ToString() == p.Radnik)
                            .Select(r => r.Radnik)
                            .FirstOrDefault() ?? string.Empty
                    })
                    .ToListAsync();

                var namirnice = await db.UlazRepromaterijal.AsNoTracking()
                    .Where(x => x.Dobavljac == id)
                    .Select(n => new StockInList
                    {
                        BrojUlaza = n.BrojUlaza,
                        Datum = n.Datum,
                        Tip = "Namirnice",
                        BrojFakture = n.BrojFakture ?? string.Empty,
                        Radnik = n.Radnik ?? string.Empty,
                        RadnikName = db.Radnici
                            .Where(r => r.IdRadnika.ToString() == n.Radnik)
                            .Select(r => r.Radnik)
                            .FirstOrDefault() ?? string.Empty
                    })
                    .ToListAsync();

                var stavkeNamirnica = await (
                    from u in db.UlazRepromaterijal.AsNoTracking()
                    join s in db.UlazRepromaterijalStavka.AsNoTracking()
                        on u.BrojUlaza equals s.BrojUlaza
                    where u.Dobavljac == id
                    select s
                ).ToListAsync();

                var vrijednostiNamirnica = stavkeNamirnica
                    .GroupBy(x => x.BrojUlaza)
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.NabavnaVrijednost));

                foreach (var ulaz in namirnice)
                    ulaz.Vrijednost = vrijednostiNamirnica.GetValueOrDefault(ulaz.BrojUlaza);

                if (!ReferenceEquals(SelectedSupplier, selected))
                    return;

                StockIn.Clear();

                foreach (var ulaz in pica.Concat(namirnice)
                    .OrderByDescending(x => x.Datum)
                    .ThenByDescending(x => x.BrojUlaza))
                {
                    StockIn.Add(ulaz);
                }

                OnPropertyChanged(nameof(IznosRacuna));
            }
            catch (Exception ex)
            {
                ShowError("Učitavanje ulaza dobavljača nije uspjelo.", ex);
            }
        }

        private void LoadFirma()
        {
            Firma = new TblFirma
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
        }

        public async Task LoadSuppliersAsync()
        {
            try
            {
                using var db = new AppDbContext();

                var rows = await db.Dobavljaci.AsNoTracking().ToListAsync();

                Suppliers.Clear();

                foreach (var row in rows)
                    Suppliers.Add(row);

                SelectedSupplier = Suppliers.FirstOrDefault();

                OnPropertyChanged(nameof(SearchSuggestions));
            }
            catch (Exception ex)
            {
                ShowError("Učitavanje dobavljača nije uspjelo.", ex);
            }
        }

        public void FilterItems(string? searchtext)
        {
            string q = (searchtext ?? string.Empty).Trim();

            SuppliersFilter.Filter = obj =>
            {
                if (obj is not TblDobavljaci d) return false;

                return string.IsNullOrEmpty(q) ||
                    (d.JIB?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (d.Dobavljac?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (d.PDV?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (d.Mjesto?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
            };

            SuppliersFilter.Refresh();

            OnPropertyChanged(nameof(SearchSuggestions));
        }

        private void ShowMessage(string title, string message)
        {
            var popup = new MyMessageBox
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            popup.MessageTitle.Text = title;
            popup.MessageText.Text = message;
            popup.ShowDialog();
        }

        private void ShowError(string message, Exception ex)
        {
            Debug.WriteLine(ex);

            ShowMessage("GREŠKA", message + Environment.NewLine + ex.Message);
        }

        protected virtual void OnErrorOccurred(string? message) => ErrorOccurred?.Invoke(this, message);

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}