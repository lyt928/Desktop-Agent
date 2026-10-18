using System.Collections.Generic;
using System.Windows;

namespace DesktopAgent
{
    public partial class WeatherWindow : DesktopAgent.Appearance.ProductWindow
    {
        // 실제 API 데이터를 받아오도록 수정된 생성자
        public WeatherWindow(string cityName, List<WeatherModel> weatherData)
        {
            InitializeComponent();

            // 창 제목 또는 상단 안내 텍스트를 "도시이름 3일 날씨 안내"로 변경
            // (만약 XAML에 x:Name="TitleText"인 TextBlock이 있다면 TitleText.Text = $"{cityName} 3일 날씨 안내"; 로 지정하세요)
            TitleTextBlock.Text = $"{cityName} 3일 날씨 안내";

            WeatherItemsControl.ItemsSource = weatherData;
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }

    public class WeatherModel
    {
        public required string Date { get; set; }
        public required string Condition { get; set; }
        public required string TempRange { get; set; }
    }
}