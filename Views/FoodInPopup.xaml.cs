using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Views
{
    public partial class FoodInPopup : Window
    {
        public bool IsUpdate { get; set; }
        public decimal EnteredPrice { get; private set; }
        public decimal EnteredQuantity { get; private set; }
        public decimal EnteredDiscount { get; private set; }
        public string Result { get; set; } = string.Empty;

        public string ArticleName { get; set; } = string.Empty;
        public decimal? ArticlePrice { get; set; }
        public decimal ArticleQty { get; set; }
        public decimal ArticleDiscount { get; set; }

        public FoodInPopup(TblRepromaterijal selectedArticle)
        {
            InitializeComponent();
            DataContext = this;

            ArticleName = selectedArticle.Repromaterijal ?? string.Empty;
            IsUpdate = false;
        }

        public FoodInPopup(TblUlazRepromaterijalStavka stavka)
        {
            InitializeComponent();
            DataContext = this;

            ArticleName = stavka.Artikl ?? string.Empty;
            ArticleQty = stavka.Kolicina;
            ArticlePrice = stavka.CijenaSaUPDV;
            ArticleDiscount = stavka.Rabat ?? 0m;
            IsUpdate = true;
        }

        private void NumberValidationHandler(object sender, TextCompositionEventArgs e)
        {
            if (sender is not TextBox textBox)
                return;

            string fullText = textBox.Text.Remove(textBox.SelectionStart, textBox.SelectionLength)
                .Insert(textBox.SelectionStart, e.Text);

            e.Handled = !System.Text.RegularExpressions.Regex.IsMatch(fullText, @"^\d*([.,]\d*)?$");
        }

        private void OKButton_Click(object sender, RoutedEventArgs e)
        {
            if (!TryReadDecimal(Cijena.Text, out decimal price) || price < 0m)
            {
                ShowValidationError("Unesite ispravnu nabavnu cijenu.", Cijena);
                return;
            }

            if (!TryReadDecimal(Kolicina.Text, out decimal quantity) || quantity <= 0m)
            {
                ShowValidationError("Količina mora biti veća od nule.", Kolicina);
                return;
            }

            decimal discount = 0m;

            if (!string.IsNullOrWhiteSpace(Popust.Text) &&
                (!TryReadDecimal(Popust.Text, out discount) || discount < 0m || discount > 100m))
            {
                ShowValidationError("Rabat mora biti između 0 i 100%.", Popust);
                return;
            }

            EnteredPrice = price;
            EnteredQuantity = quantity;
            EnteredDiscount = discount;

            DialogResult = true;
        }

        private static bool TryReadDecimal(string text, out decimal value)
        {
            return decimal.TryParse(text.Trim().Replace(',', '.'),
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out value);
        }

        private void ShowValidationError(string message, TextBox textBox)
        {
            var popup = new MyMessageBox
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            popup.MessageTitle.Text = "GREŠKA";
            popup.MessageText.Text = message;
            popup.ShowDialog();

            textBox.Focus();
            textBox.SelectAll();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            InitializeFields();
            SetFocus();
        }

        private void InitializeFields()
        {
            Article.Text = ArticleName;

            if (IsUpdate)
            {
                Cijena.Text = ArticlePrice?.ToString("0.00##########################") ?? "0.00";
                Kolicina.Text = ArticleQty.ToString("0.############################");
                Popust.Text = ArticleDiscount.ToString("0.00##########################");
            }
            else
            {
                Cijena.Text = "0.00";
                Kolicina.Text = "1";
                Popust.Text = "0.00";
            }
        }

        private void SetFocus()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Cijena.Focus();
                Cijena.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        private void TextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                OKButton_Click(sender, e);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelButton_Click(sender, e);
            }
        }

        private void TextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox textBox)
                textBox.SelectAll();
        }

        private void Window_ContentRendered(object sender, EventArgs e)
        {
            Opacity = 1;
        }
    }
}