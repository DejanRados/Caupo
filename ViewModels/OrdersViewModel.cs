using Caupo.Data;
using Caupo.Models;
using Caupo.Properties;
using Caupo.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using static Caupo.Data.DatabaseTables;

namespace Caupo.ViewModels
{
    public class OrdersViewModel : INotifyPropertyChanged
    {
        private ObservableCollection<RacunStavka> _stavkeRacuna = [];
        private ObservableCollection<TblNarudzbe> _narudzbe = [];
        private ObservableCollection<TblNarudzbeStavke> _narudzbeStavke = [];
        private string? _imagePathSaveButton;
        private string? _imagePathDeleteButton;
        private int? _idStola;
        private string? _imeStola;
        private string? _sala;

        public ObservableCollection<RacunStavka> StavkeRacuna
        {
            get => _stavkeRacuna;
            set
            {
                if (ReferenceEquals(_stavkeRacuna, value))
                    return;

                _stavkeRacuna = value ?? [];
                OnPropertyChanged();
            }
        }

        public ObservableCollection<TblNarudzbe> Narudzbe
        {
            get => _narudzbe;
            set
            {
                if (ReferenceEquals(_narudzbe, value))
                    return;

                _narudzbe = value ?? [];
                OnPropertyChanged();
            }
        }

        public ObservableCollection<TblNarudzbeStavke> NarudzbeStavke
        {
            get => _narudzbeStavke;
            set
            {
                if (ReferenceEquals(_narudzbeStavke, value))
                    return;

                _narudzbeStavke = value ?? [];
                OnPropertyChanged();
            }
        }

        public string? ImagePathSaveButton
        {
            get => _imagePathSaveButton;
            private set
            {
                if (_imagePathSaveButton == value)
                    return;

                _imagePathSaveButton = value;
                OnPropertyChanged();
            }
        }

        public string? ImagePathDeleteButton
        {
            get => _imagePathDeleteButton;
            private set
            {
                if (_imagePathDeleteButton == value)
                    return;

                _imagePathDeleteButton = value;
                OnPropertyChanged();
            }
        }

        public int? IdStola
        {
            get => _idStola;
            set
            {
                if (_idStola == value)
                    return;

                _idStola = value;
                OnPropertyChanged();
            }
        }

        public string? ImeStola
        {
            get => _imeStola;
            set
            {
                if (_imeStola == value)
                    return;

                _imeStola = value;
                OnPropertyChanged();
            }
        }

        public string? Sala
        {
            get => _sala;
            set
            {
                if (_sala == value)
                    return;

                _sala = value;
                OnPropertyChanged();
            }
        }

        public OrdersViewModel(ObservableCollection<RacunStavka>? stavkeRacuna = null)
        {
            StavkeRacuna = stavkeRacuna ?? new ObservableCollection<RacunStavka>();
            SetImages();
        }

        public Task<List<OrdersService.OccupiedTableInfo>> LoadOccupiedTablesAsync()
        {
            return OrdersService.LoadOccupiedTablesAsync();
        }

        private void SetImages()
        {
            bool tamna = string.Equals(Settings.Default.Tema, "Tamna", StringComparison.OrdinalIgnoreCase);
            string folder = tamna ? "Dark" : "Light";

            ImagePathSaveButton = $"pack://application:,,,/Images/{folder}/save.png";
            ImagePathDeleteButton = $"pack://application:,,,/Images/{folder}/delete.png";
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}