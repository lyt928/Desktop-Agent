using System.Collections.Generic;
using System.Windows;

namespace DesktopAgent
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            LoadWeatherData();
        }

        private void LoadWeatherData()
        {
            // 실제 구현 시 날씨 API(OpenWeather 등)나 비동기 데이터 서비스를 연동합니다.
            var mockWeatherList = new List<WeatherModel>
            {
                new WeatherModel { Date = "오늘 (수)", Condition = "맑음", TempRange = "15°C / 22°C" },
                new WeatherModel { Date = "내일 (목)", Condition = "구름 조금", TempRange = "14°C / 20°C" },
                new WeatherModel { Date = "모레 (금)", Condition = "비 소식", TempRange = "12°C / 17°C" }
            };

            WeatherItemsControl.ItemsSource = mockWeatherList;
        }
    }
}