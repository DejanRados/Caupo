using System.Windows;
using System.Windows.Controls;

namespace Caupo.Views
{
    public partial class BuyerPopup : Window
    {
        public BuyerPopup()
        {
            InitializeComponent();
        }

        private void TextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox textBox)
                textBox.SelectAll();
        }
    }
}