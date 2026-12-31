using Caupo.Data;
using Caupo.Properties;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.EntityFrameworkCore;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Caupo.ViewModels
{
    public class LoginPageViewModel : ObservableObject
    {
        private string? _radnik;
        private int? _lozinka;
        private DatabaseTables.TblRadnici? _selectedUser;

        public ObservableCollection<DatabaseTables.TblRadnici> Workers { get; set; } = new();

        public string? radnik
        {
            get => _radnik;
            set => SetProperty(ref _radnik, value);
        }

        public int? lozinka
        {
            get => _lozinka;
            set => SetProperty(ref _lozinka, value);
        }

        public DatabaseTables.TblRadnici? SelectedUser
        {
            get => _selectedUser;
            set => SetProperty(ref _selectedUser, value);
        }

        private Brush? _fontColor;

        public Brush? FontColor
        {
            get => _fontColor;
            set => SetProperty(ref _fontColor, value);
        }

        private Brush? _backColor;

        public Brush? BackColor
        {
            get => _backColor;
            set => SetProperty(ref _backColor, value);
        }

        private string? _imagePathLogo;

        public string? ImagePathLogo
        {
            get => _imagePathLogo;
            set
            {
                _imagePathLogo = value;
                OnPropertyChanged(nameof(ImagePathLogo));
            }
        }

        private string? _imagePathLogoSmall;

        public string? ImagePathLogoSmall
        {
            get => _imagePathLogoSmall;
            set
            {
                _imagePathLogoSmall = value;
                OnPropertyChanged(nameof(ImagePathLogoSmall));
            }
        }

        public LoginPageViewModel()
        {
            Start();
        }

        public async void Start()
        {
            await LoadRadniciAsync();
            await SetImage();
        }

        public async Task SetImage()
        {
            await Task.Delay(1);

            string tema = Settings.Default.Tema;

            if (tema == "Tamna")
            {
                Debug.WriteLine("Aktivna tema koju vidi viewmodel je : " + tema);

                ImagePathLogo = "pack://application:,,,/Images/caupolight.svg";
                ImagePathLogoSmall = "pack://application:,,,/Images/logowhite.svg";
                FontColor = new SolidColorBrush(Color.FromRgb(212, 212, 212));
                BackColor = new SolidColorBrush(Color.FromArgb(0xFF, 0x28, 0x28, 0x28));
            }
            else
            {
                ImagePathLogo = "pack://application:,,,/Images/caupodark.svg";
                ImagePathLogoSmall = "pack://application:,,,/Images/logodark.svg";
                FontColor = new SolidColorBrush(Color.FromRgb(50, 50, 50));
                BackColor = new SolidColorBrush(Color.FromArgb(0xFF, 0xf8, 0xf8, 0xf8));
            }
        }

        private async Task LoadRadniciAsync()
        {
            using var db = new AppDbContext();

            var radnici = await db.Radnici.AsNoTracking()
                .Where(x => x.Aktivan)
                .ToListAsync();

            Debug.WriteLine($"[LOGIN] Učitano aktivnih radnika: {radnici.Count}");

            Workers.Clear();

            foreach (var radnik in radnici)
                Workers.Add(radnik);
        }
    }
}