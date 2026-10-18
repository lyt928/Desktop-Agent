using System;
using System.Collections.Generic;
using DesktopAgent.Features;
using DesktopAgent.Features.StickyNotes;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using DesktopAgent.Views;
using DesktopAgent.Services;

namespace DesktopAgent.Common.Navigation;

public enum FeatureAvailability { Planned, Available, SetupRequired, Unavailable }

public sealed record FeatureEntry(string Id, string Label,
    FeatureAvailability Availability = FeatureAvailability.Planned, Action? Open = null)
{
    public bool CanOpen => Availability == FeatureAvailability.Available && Open is not null;
    public string Status => Availability switch
    {
        FeatureAvailability.Available when Open is not null => "사용 가능",
        FeatureAvailability.SetupRequired => "연결 설정 필요",
        FeatureAvailability.Unavailable => "사용 불가",
        _ => "준비 중"
    };
}

public sealed record FeatureGroup(string Id, string Label, IReadOnlyList<FeatureEntry> Entries)
{
    public FeatureEntry? DirectEntry => Id is "Files" or "Chat" && Entries.Count == 1 && Entries[0].CanOpen
        ? Entries[0] : null;
}

public static class FeatureCatalog
{
    public static Action? OpenTimer { private get; set; }
    private static Action? calendarOpen;
    private static Action? recordingOpen;
    private static Action? chatOpen;
    private static Action? newsOpen;
    public static void ConfigureNews(Action? open) { newsOpen = open; Groups = BuildGroups(); }
    public static void ConfigureChat(Action? open) { chatOpen = open; Groups = BuildGroups(); }
    public static void ConfigureRecording(Action? open) { recordingOpen = open; Groups = BuildGroups(); }

    public static IReadOnlyList<FeatureGroup> Groups { get; private set; } = BuildGroups();

    public static void ConfigureCalendar(Action open)
    {
        calendarOpen = open ?? throw new ArgumentNullException(nameof(open));
        Groups = BuildGroups();
    }

    private static IReadOnlyList<FeatureGroup> BuildGroups() => Array.AsReadOnly(new[]
    {
        new FeatureGroup("Recording", "녹음·같이보기", Array.AsReadOnly(new[] {
            new FeatureEntry("RecordingSummary", "회의록 녹음·요약", recordingOpen == null ? FeatureAvailability.Planned : FeatureAvailability.Available, recordingOpen),
            new FeatureEntry("WatchTogether", "같이보기"),
            new FeatureEntry("Translation", "실시간 음성 번역", FeatureAvailability.Available, () => {
                Application.Current.Dispatcher.Invoke(() => {
                    var mainWindow = Application.Current.MainWindow;

                    var subtitleWindow = new SubtitleWindow();
                    subtitleWindow.Owner = mainWindow;

                    if (mainWindow != null)
                    {
                        subtitleWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                        subtitleWindow.Loaded += (s, e) => {
                            subtitleWindow.Left = mainWindow.Left + (mainWindow.Width / 2) - (subtitleWindow.ActualWidth / 2);
                            subtitleWindow.Top = mainWindow.Top + mainWindow.Height + 10;
                        };
                    }

                    subtitleWindow.Show();

                    var speechService = new SpeechService();
                    speechService.OnSpeechRecognized += (sender, recognizedText) => {
                        Application.Current.Dispatcher.Invoke(() => {
                            subtitleWindow.SubtitleTextBlock.Text = recognizedText;
                        });
                    };

                    speechService.StartListening();

                    subtitleWindow.Closed += (s, e) => {
                        speechService.StopListening();
                    };
                });
            })
        })),

        new FeatureGroup("Schedule", "일정·메모", Array.AsReadOnly(new[] {
            calendarOpen is null
                ? new FeatureEntry("Calendar", "캘린더")
                : new FeatureEntry("Calendar", "캘린더", FeatureAvailability.Available, calendarOpen),
            new FeatureEntry("Todos", "Todo list", FeatureAvailability.Available, PersonalOrganizerWindow.OpenTodos),
            new FeatureEntry("StickyNotes", "스티커 메모", FeatureAvailability.Available, StickyNoteWindow.OpenNew),
            new FeatureEntry("ScheduleAutomation", "일정 등록", chatOpen is null ? FeatureAvailability.Planned : FeatureAvailability.Available, chatOpen) })),

        new FeatureGroup("Files", "펫 창고", Array.AsReadOnly(new[] {
            new FeatureEntry("StorageOpen", "창고 열기 · 파일/폴더 추가", FeatureAvailability.Available,
                () => ((App)System.Windows.Application.Current).Storage.Show()) })),

        new FeatureGroup("Chat", "채팅", Array.AsReadOnly(new[] { new FeatureEntry("Chat", "채팅 열기 · 모형", chatOpen is null ? FeatureAvailability.Planned : FeatureAvailability.Available, chatOpen) })),

        new FeatureGroup("Automation", "자동화", Array.AsReadOnly(new[] {
            new FeatureEntry("News", "데일리 신문", newsOpen is null ? FeatureAvailability.Planned : FeatureAvailability.Available, newsOpen),
            new FeatureEntry("Weather", "날씨 안내", FeatureAvailability.Available, () => {
                Application.Current.Dispatcher.Invoke(() => {
                    var mainWindow = Application.Current.MainWindow;

                    var inputDialog = new CityInputDialog();
                    inputDialog.Owner = mainWindow;

                    bool? result = inputDialog.ShowDialog();

                    if (result != true || string.IsNullOrWhiteSpace(inputDialog.InputCity))
                        return;

                    string cityName = inputDialog.InputCity.Trim();

                    var coords = cityName switch
                    {
                        "서울" => (nx: "60", ny: "127"),
                        "부산" => (nx: "98", ny: "76"),
                        "인천" => (nx: "55", ny: "124"),
                        "대구" => (nx: "89", ny: "90"),
                        "대전" => (nx: "67", ny: "100"),
                        "광주" => (nx: "58", ny: "74"),
                        "울산" => (nx: "102", ny: "84"),
                        "화성" => (nx: "60", ny: "120"),
                        "제주" => (nx: "52", ny: "38"),
                        _      => (nx: "60", ny: "127")
                    };

                    Task.Run(async () => {
                        try
                        {
                            string apiKey = DesktopAgent.Features.Weather.WeatherApiSettings.Read();

                            string baseDate = DateTime.Now.ToString("yyyyMMdd");
                            string baseTime = "0500";

                            string url = $"https://apis.data.go.kr/1360000/VilageFcstInfoService_2.0/getVilageFcst?" +
                                         $"serviceKey={Uri.EscapeDataString(apiKey)}&numOfRows=1000&pageNo=1&dataType=JSON" +
                                         $"&base_date={baseDate}&base_time={baseTime}&nx={coords.nx}&ny={coords.ny}";

                            using var client = new HttpClient();
                            string responseString = await client.GetStringAsync(url);

                            using var doc = JsonDocument.Parse(responseString);
                            var items = doc.RootElement
                                .GetProperty("response")
                                .GetProperty("body")
                                .GetProperty("items")
                                .GetProperty("item");

                            var dailyData = new Dictionary<string, (double minTemp, double maxTemp, string skyCondition)>();

                            foreach (var item in items.EnumerateArray())
                            {
                                string fcstDate = item.GetProperty("fcstDate").GetString() ?? "";
                                string category = item.GetProperty("category").GetString() ?? "";
                                string fcstValue = item.GetProperty("fcstValue").GetString() ?? "";

                                if (fcstDate.Length == 8)
                                {
                                    string dateKey = $"{fcstDate.Substring(4, 2)}-{fcstDate.Substring(6, 2)}";

                                    if (!dailyData.ContainsKey(dateKey))
                                    {
                                        dailyData[dateKey] = (999, -999, "맑음");
                                    }

                                    var current = dailyData[dateKey];

                                    if (category == "TMP" && double.TryParse(fcstValue, out double temp))
                                    {
                                        if (temp < current.minTemp) current.minTemp = temp;
                                        if (temp > current.maxTemp) current.maxTemp = temp;
                                    }
                                    else if (category == "SKY")
                                    {
                                        string sky = fcstValue switch
                                        {
                                            "1" => "맑음",
                                            "3" => "구름많음",
                                            "4" => "흐림",
                                            _ => "맑음"
                                        };
                                        current.skyCondition = sky;
                                    }

                                    dailyData[dateKey] = current;
                                }
                            }

                            var weatherList = new List<WeatherModel>();
                            foreach (var kvp in dailyData)
                            {
                                if (weatherList.Count < 3)
                                {
                                    weatherList.Add(new WeatherModel
                                    {
                                        Date = kvp.Key,
                                        Condition = kvp.Value.skyCondition,
                                        TempRange = $"{kvp.Value.minTemp:F0}°C / {kvp.Value.maxTemp:F0}°C"
                                    });
                                }
                            }

                            Application.Current.Dispatcher.Invoke(() => {
                                var weatherWindow = new WeatherWindow(cityName, weatherList);
                                weatherWindow.Owner = mainWindow;

                                if (mainWindow != null)
                                {
                                    weatherWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                                    weatherWindow.Loaded += (s, e) => {
                                        weatherWindow.Left = mainWindow.Left + (mainWindow.Width / 2) - (weatherWindow.ActualWidth / 2);
                                        weatherWindow.Top = mainWindow.Top - weatherWindow.ActualHeight - 5;
                                    };
                                }

                                weatherWindow.ShowDialog();
                            });
                        }
                        catch (Exception ex)
                        {
                            Application.Current.Dispatcher.Invoke(() => {
                                DesktopAgent.Appearance.ProductDialog.Show(ex is DesktopAgent.Features.Weather.WeatherConfigurationException ? ex.Message : "기상청 날씨 정보를 불러오는 데 실패했습니다. 네트워크 또는 API 설정을 확인하세요.", "오류");
                            });
                        }
                    });
                });
            })
        })),

        new FeatureGroup("Tools", "도구", Array.AsReadOnly(new[] {
            new FeatureEntry("Timer", "포모도로 & 타이머", FeatureAvailability.Available, () => OpenTimer?.Invoke()),
            new FeatureEntry("Resources", "리소스 모니터링") }))
    });

    public static FeatureEntry CharacterInteraction { get; } = new("CharacterInteraction", "캐릭터 상호작용 추가");
}
