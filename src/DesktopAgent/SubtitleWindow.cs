using System.Windows;

namespace DesktopAgent.Views
{
    public partial class SubtitleWindow : DesktopAgent.Appearance.ProductWindow
    {
        public SubtitleWindow()
        {
            Headerless=true;SkipEntrance=true;
            InitializeComponent();
        }
    }
}
