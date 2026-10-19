using System.Windows;

namespace DesktopAgent.Views
{
    public partial class CityInputDialog : DesktopAgent.Appearance.ProductWindow
    {
        public string InputCity { get; private set; } = string.Empty;

        public CityInputDialog()
        {
        LocalMotion=true;
            InitializeComponent();
            CityTextBox.Focus();
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            InputCity = CityTextBox.Text.Trim();
            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}