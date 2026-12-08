using Caupo.Data;
using Caupo.Helpers;
using Caupo.Server;
using Caupo.Services;
using Caupo.ViewModels;
using QRCoder;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Caupo.Views
{
    public partial class HomePage : UserControl
    {
        public HomePage()
        {
            InitializeComponent();
            DataContext = new HomeViewModel();
            lblUlogovaniKorisnik.Text = Globals.ulogovaniKorisnik.Radnik;
        }

        private void FadeInOut(object sender)
        {
            if (sender is Button button)
            {
                DoubleAnimation fadeInAnimation = new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    Duration = new Duration(TimeSpan.FromSeconds(0.5))
                };

                button.BeginAnimation(UIElement.OpacityProperty, fadeInAnimation);
            }
        }

        private void KasaButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                var stopwatch = Stopwatch.StartNew();

                FadeInOut(button);

                var page = new KasaPage();
                page.DataContext = new KasaViewModel();
                page.Tag = stopwatch;

                PageNavigator.NavigateWithFade(page);
            }
        }

        private void StoloviButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new OrdersPage());
            }
        }

        private void RacuniButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new ReceiptsPage());
            }
        }

        private void ArtikliButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new ArticlesPage());
            }
        }

        private void UlazPiceButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new BeverageInPage());
            }
        }

        private void UlazNamirnicaButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new FoodInPage());
            }
        }

        private void PodesavanjeButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new SettingsPage());
            }
        }

        private void KnjigaSankaButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                var db = new AppDbContext();
                var service = new KnjigaSankaService(db);

                FadeInOut(button);
                PageNavigator.NavigateWithFade(new KnjigaSankaPage());
            }
        }

        private void KnjigaKuhinjeButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                var db = new AppDbContext();
                var service = new KnjigaKuhinjeService(db);

                FadeInOut(button);
                PageNavigator.NavigateWithFade(new KnjigaKuhinjePage());
            }
        }

        private void NamirniceButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new IngredientsPage());
            }
        }

        private void NormativiButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new NormsPage());
            }
        }

        private void NivelacijaButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
                FadeInOut(button);
        }

        private void KupciButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new BuyersPage());
            }
        }

        private void AnalizaButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new DashboardPage());
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Application.Current.Shutdown();
        }

        private void DobavljaciButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new SuppliersPage());
            }
        }

        private void LicencaButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new LicenseActivationPage());
            }
        }

        private void LicenseButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button)
            {
                FadeInOut(button);
                PageNavigator.NavigateWithFade(new LicensePaymentPage());
            }
        }

        // =====================================================
        // STATUS SERVERA I QR KOD
        // =====================================================

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            RefreshServerStatus();
        }

        private void RefreshServerStatus()
        {
            qrCodeImage.Source = null;

            try
            {
                if (!CashRegisterConfigurationService.IsMainCashRegister)
                {
                    SetServerStatus(false, "CaupoMobile se povezuje na glavnu kasu.");
                    return;
                }

                var connection = HttpApiServer.ConnectionInfo;

                if (connection == null)
                {
                    SetServerStatus(false, "Server za CaupoMobile nije pokrenut.");
                    return;
                }

                var ipAddress = GetServerIpAddress();

                if (ipAddress == null)
                {
                    SetServerStatus(false, "Nije pronađena lokalna mrežna adresa.");
                    return;
                }

                string serverUrl = $"https://{ipAddress}:{connection.Port}";
                string qrText = $"CAUPO|{serverUrl}|{connection.Fingerprint}";

                using var generator = new QRCodeGenerator();
                using QRCodeData qrData = generator.CreateQrCode(qrText, QRCodeGenerator.ECCLevel.M);
                using var qrCode = new QRCode(qrData);

                using var bitmap = qrCode.GetGraphic(
                    pixelsPerModule: 10,
                    darkColor: System.Drawing.Color.Black,
                    lightColor: System.Drawing.Color.White,
                    drawQuietZones: true);

                qrCodeImage.Source = BitmapToImageSource(bitmap);

                SetServerStatus(true, $"CaupoMobile: {serverUrl}");

                Debug.WriteLine($"[SERVER] QR kod generisan za {serverUrl}.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SERVER] Greška pri generisanju QR koda: " + ex);

                SetServerStatus(false, "Povezivanje sa CaupoMobile nije dostupno.");
            }
        }

        private static IPAddress? GetServerIpAddress()
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(x => x.OperationalStatus == OperationalStatus.Up &&
                    x.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                    x.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .SelectMany(adapter =>
                {
                    var properties = adapter.GetIPProperties();

                    bool hasGateway = properties.GatewayAddresses.Any(g =>
                        g.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !g.Address.Equals(IPAddress.Any));

                    bool isLan = adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT ||
                        adapter.NetworkInterfaceType == NetworkInterfaceType.FastEthernetFx;

                    return properties.UnicastAddresses
                        .Where(x => x.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(x.Address) &&
                            !x.Address.Equals(IPAddress.Any))
                        .Select(x => new
                        {
                            Address = x.Address,
                            HasGateway = hasGateway,
                            IsLan = isLan
                        });
                })
                .OrderByDescending(x => x.IsLan)
                .ThenByDescending(x => x.HasGateway)
                .ToList();

            string? configuredIp = Properties.Settings.Default.ServerIP?.Trim();

            if (IPAddress.TryParse(configuredIp, out var configuredAddress))
            {
                var configured = addresses.FirstOrDefault(x => x.Address.Equals(configuredAddress));

                if (configured != null)
                    return configured.Address;
            }

            return addresses.FirstOrDefault()?.Address;
        }

        private void SetServerStatus(bool active, string message)
        {
            string image = active ? "green.png" : "red.png";

            imgServer.Source = new BitmapImage(
                new Uri($"pack://application:,,,/Images/{image}"));

            lblServer.Content = message;
        }

        private static BitmapSource BitmapToImageSource(System.Drawing.Bitmap bitmap)
        {
            using var memory = new System.IO.MemoryStream();

            bitmap.Save(memory, System.Drawing.Imaging.ImageFormat.Png);
            memory.Position = 0;

            var bitmapImage = new BitmapImage();

            bitmapImage.BeginInit();
            bitmapImage.StreamSource = memory;
            bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
            bitmapImage.EndInit();
            bitmapImage.Freeze();

            return bitmapImage;
        }
    }
}