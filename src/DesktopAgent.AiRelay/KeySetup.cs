using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopAgent.AiRelay;

public static class KeySetup
{
    public static bool IsValid(string value) => value.StartsWith("sk-", StringComparison.Ordinal) &&
        value.Length is >= 20 and <= 512 && value.All(c => c is >= '!' and <= '~');

    public static int Run()
    {
        int result = 1;
        var thread = new Thread(() =>
        {
            try
            {
                bool saved = false;
                var window = CreateWindow(value =>
                {
                    new RelaySecrets(RelaySecrets.DefaultDirectory).Write("openai-key.dpapi", value);
                    saved = true;
                });
                window.ShowDialog();
                if (saved) result = 0;
            }
            catch { /* Never show credential-bearing exception details. */ }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    public static Window CreateWindow(Action<string> save)
    {
        bool stored = false;
        var window = new Window
        {
            Title = "OpenAI API 키 저장", Width = 490, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FontFamily = new FontFamily("Malgun Gothic"), FontSize = 14, Background = Brushes.White
        };
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = "OpenAI API 키", FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "아래 칸에 키를 붙여넣으세요 (Ctrl+V).\n입력값은 숨겨지며 외부 호출은 하지 않습니다.",
            Margin = new Thickness(0, 12, 0, 14), TextWrapping = TextWrapping.Wrap });
        var password = new PasswordBox { Name = "ApiKeyInput", Padding = new Thickness(8), MaxLength = 512 };
        System.Windows.Automation.AutomationProperties.SetName(password, "OpenAI API 키");
        panel.Children.Add(password);
        var status = new TextBlock { Name = "KeySetupStatus", Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(status);
        panel.Children.Add(new TextBlock { Text = "현재 Windows 사용자 전용 암호화 · OneDrive 밖 로컬 저장",
            FontSize = 12, Foreground = Brushes.DimGray, Margin = new Thickness(0, 12, 0, 16), TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "닫기", IsCancel = true, Padding = new Thickness(14, 7, 14, 7), MinWidth = 70 };
        cancel.Click += (_, _) => { if (stored) window.DialogResult = true; else window.Close(); };
        var submit = new Button { Name = "SaveApiKey", Content = "암호화 저장", IsDefault = true,
            Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
        submit.Click += (_, _) =>
        {
            string value = password.Password.Trim();
            if (!IsValid(value))
            {
                status.Text = "sk-로 시작하는 API 키 전체를 붙여넣어 주세요.";
                password.Focus();
                return;
            }
            try
            {
                save(value);
                stored = true;
                password.Clear();
                status.Text = "암호화 저장했습니다. 외부 호출은 수행하지 않았습니다.";
                submit.IsEnabled = false;
                password.IsEnabled = false;
                cancel.Content = "완료";
            }
            catch { status.Text = "저장하지 못했습니다. Windows 사용자와 로컬 저장 권한을 확인하세요."; }
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(submit);
        panel.Children.Add(buttons);
        window.Content = panel;
        window.Loaded += (_, _) => password.Focus();
        window.Closed += (_, _) => password.Clear();
        return window;
    }
}
