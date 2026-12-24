using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Caupo.Models
{
    public class RacunStavka : INotifyPropertyChanged
    {
        private decimal? _quantity;
        private decimal? _unitPrice;
        private string? _note;
        private string? _printed;

        public int? ArtiklId { get; set; }
        public int? BrojRacuna { get; set; }
        public string? Name { get; set; }
        public string? Sifra { get; set; }
        public string? Naziv { get; set; }

        public decimal? Quantity
        {
            get => _quantity;
            set
            {
                if (_quantity == value) return;
                _quantity = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TotalAmount));
            }
        }

        public decimal? UnitPrice
        {
            get => _unitPrice;
            set
            {
                if (_unitPrice == value) return;
                _unitPrice = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TotalAmount));
            }
        }

        public decimal? TotalAmount => UnitPrice.HasValue && Quantity.HasValue
            ? CalculateTotalAmount(Quantity.Value, UnitPrice.Value) : null;

        public static decimal CalculateTotalAmount(decimal quantity, decimal unitPrice) =>
            Math.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero);

        public int? PoreskaStopa { get; set; }
        public bool PorezNaPotrosnju { get; set; }
        public int? JedinicaMjere { get; set; }

        public string JedinicaMjereName => JedinicaMjere switch
        {
            1 => "kom",
            2 => "kg",
            3 => "m",
            4 => "m2",
            5 => "m3",
            6 => "lit",
            7 => "tona",
            8 => "g",
            9 => "por",
            10 => "pak",
            _ => ""
        };

        // 0 = ŠANK, 1 = KUHINJA
        public int? Proizvod { get; set; }

        public bool Koktel { get; set; }

        public string? Printed
        {
            get => _printed;
            set
            {
                if (_printed == value) return;
                _printed = value;
                OnPropertyChanged();
            }
        }

        public string? Note
        {
            get => _note;
            set
            {
                if (_note == value) return;
                _note = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}