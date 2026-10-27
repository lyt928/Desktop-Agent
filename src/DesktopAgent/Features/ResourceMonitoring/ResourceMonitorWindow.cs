using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed class ResourceMonitorWindow : Window
{
    private static readonly Brush BackgroundBrush = MakeBrush("#F4F7FA");
    private static readonly Brush CardBrush = Brushes.White;
    private readonly ResourceMonitorSession session;
    private readonly TextBlock state = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock current = new() { FontSize = 26, FontWeight = FontWeights.Bold };
    private readonly TextBlock forecast = new() { FontSize = 26, FontWeight = FontWeights.Bold };
    private readonly TextBlock detail = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock previewStatus = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel processes = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button toggle = new() { MinWidth = 150, Padding = new Thickness(14, 8, 14, 8) };
    private readonly Button preview = new() { MinWidth = 150, Padding = new Thickness(14, 8, 14, 8) };
    private readonly Button aiToggle = new() { Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button aiImport = new() { Content = "AI 모델 불러오기", Padding = new Thickness(12, 7, 12, 7) };
    private readonly TextBlock aiMode = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock aiActionStatus = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private bool busy;

    public ResourceMonitorWindow(ResourceMonitorSession session, CharacterWindow character)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        ArgumentNullException.ThrowIfNull(character);
        Owner = character;
        Title = "Desktop Agent · 리소스 모니터링";
        Width = 600;
        Height = 590;
        MinWidth = 500;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = BackgroundBrush;
        FontFamily = new FontFamily("Malgun Gothic");

        var content = new StackPanel { Margin = new Thickness(24) };
        Content = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        content.Children.Add(new TextBlock
        {
            Text = "리소스 모니터링",
            FontSize = 25,
            FontWeight = FontWeights.Bold,
            Foreground = MakeBrush("#17212B")
        });
        content.Children.Add(new TextBlock
        {
            Text = "이 PC의 메모리 흐름을 로컬에서 살펴보고, 5분 뒤 여유 메모리 부족이 예상되면 알려드립니다.",
            Margin = new Thickness(0, 8, 0, 18),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = MakeBrush("#52606D")
        });

        var previewControls = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        preview.Content = "가상 경고 미리보기";
        preview.ToolTip = "합성 표본으로 캐릭터 알림만 확인합니다. 실제 메모리·DB·설정은 변경하지 않습니다.";
        preview.Click += (_, _) => ShowSyntheticWarningPreview();
        previewControls.Children.Add(preview);
        previewStatus.Text = "가상 경고 미리보기는 저장 없이 캐릭터 알림 흐름만 확인합니다.";
        previewStatus.Margin = new Thickness(2, 6, 2, 0);
        previewStatus.Foreground = MakeBrush("#52606D");
        previewControls.Children.Add(previewStatus);
        content.Children.Add(previewControls);

        var controls = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        toggle.Content = session.IsEnabled ? "모니터링 끄기" : "모니터링 켜기";
        toggle.Click += async (_, _) => await ToggleAsync();
        DockPanel.SetDock(toggle, Dock.Right);
        controls.Children.Add(toggle);
        state.VerticalAlignment = VerticalAlignment.Center;
        controls.Children.Add(state);
        content.Children.Add(controls);

        var aiCard = MakeCard();
        var aiContent = new StackPanel();
        aiContent.Children.Add(aiMode);
        aiContent.Children.Add(new TextBlock
        {
            Text = "AI는 이 PC에서 실행되는 실험용 예측입니다. 실제 부족 경고 성능은 검증 중이며, AI 오류 시 추세 예측으로 전환합니다.",
            FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10)
        });
        var aiControls = new WrapPanel();
        aiToggle.Click += async (_, _) => await ChangeAiAsync(
            () => session.SetAiEnabledAsync(!session.AiStatus.Enabled), "예측 방식 설정을 저장했습니다.");
        aiImport.ToolTip = "학습 결과 폴더의 change-model.zip을 선택합니다. 같은 폴더의 학습 보고서도 필요합니다.";
        aiImport.Click += async (_, _) => await ImportAiAsync();
        aiControls.Children.Add(aiToggle);
        aiControls.Children.Add(aiImport);
        aiContent.Children.Add(aiControls);
        aiContent.Children.Add(aiActionStatus);
        aiCard.Child = aiContent;
        content.Children.Add(aiCard);

        var metrics = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        metrics.ColumnDefinitions.Add(new ColumnDefinition());
        metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        metrics.ColumnDefinitions.Add(new ColumnDefinition());
        metrics.Children.Add(MakeMetricCard("현재 사용 가능", current, 0));
        metrics.Children.Add(MakeMetricCard("5분 뒤 예상", forecast, 2));
        content.Children.Add(metrics);

        var forecastCard = MakeCard();
        detail.Margin = new Thickness(0);
        forecastCard.Child = detail;
        content.Children.Add(forecastCard);

        var processCard = MakeCard();
        var processContent = new StackPanel();
        processContent.Children.Add(new TextBlock
        {
            Text = "메모리를 많이 사용하는 프로세스",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = MakeBrush("#17212B")
        });
        processContent.Children.Add(processes);
        processCard.Child = processContent;
        content.Children.Add(processCard);

        content.Children.Add(new TextBlock
        {
            Text = "프로세스를 자동으로 종료하지 않습니다. 측정 기록은 이 PC에 저장하고 7일이 지나면 정리합니다. 모니터링을 켜면 창을 닫아도 앱 실행 중 계속 수집하며, 다음 앱 실행 때 자동으로 시작합니다.",
            Margin = new Thickness(2, 6, 2, 0),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = MakeBrush("#66727D")
        });

        session.SnapshotChanged += OnSnapshotChanged;
        Closed += (_, _) => session.SnapshotChanged -= OnSnapshotChanged;
        Render(session.Snapshot);
    }

    private async System.Threading.Tasks.Task ToggleAsync()
    {
        if (busy) return;
        busy = true;
        SetControlsEnabled(false);
        try
        {
            await session.SetEnabledAsync(!session.IsEnabled);
        }
        catch (Exception)
        {
            state.Text = "설정을 저장하거나 수집을 시작하지 못했습니다.";
        }
        finally
        {
            busy = false;
            SetControlsEnabled(true);
            toggle.Content = session.IsEnabled ? "모니터링 끄기" : "모니터링 켜기";
            Render(session.Snapshot);
        }
    }

    private async Task ImportAiAsync()
    {
        if (busy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "변화량 AI 학습 모델 선택", Filter = "변화량 모델 (change-model.zip)|change-model.zip",
            CheckFileExists = true, Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
            await ChangeAiAsync(() => session.ImportAiModelAsync(dialog.FileName), "모델을 저장하고 AI 예측(실험)을 켰습니다.");
    }

    private async Task ChangeAiAsync(Func<Task> change, string success)
    {
        if (busy) return;
        busy = true;
        SetControlsEnabled(false);
        aiActionStatus.Text = "AI 모델 설정을 적용하고 있습니다…";
        try
        {
            await change();
            aiActionStatus.Text = session.AiStatus.Enabled && !session.AiStatus.IsLoaded
                ? session.AiStatus.Message : success;
        }
        catch (Exception exception)
        {
            aiActionStatus.Text = exception is System.IO.InvalidDataException
                ? exception.Message : "AI 모델을 적용하지 못했습니다. 모델과 학습 보고서가 같은 폴더에 있는지 확인해 주세요.";
        }
        finally
        {
            busy = false;
            SetControlsEnabled(true);
            Render(session.Snapshot);
        }
    }

    private void SetControlsEnabled(bool value)
    {
        toggle.IsEnabled = value;
        preview.IsEnabled = value;
        aiToggle.IsEnabled = value;
        aiImport.IsEnabled = value;
    }

    private void ShowSyntheticWarningPreview()
    {
        ResourceMonitorPreviewResult result = session.PreviewSyntheticWarning();
        previewStatus.Text = result switch
        {
            ResourceMonitorPreviewResult.Displayed => "가상 경고 알림을 보냈습니다. 합성 표본은 DB에 저장되지 않았습니다.",
            ResourceMonitorPreviewResult.Deferred => "알림이 현재 표시되지 않았습니다. 캐릭터 상태를 확인한 뒤 다시 시도해 주세요.",
            _ => "가상 예측을 만들지 못했습니다. 다시 시도해 주세요."
        };
    }

    private void OnSnapshotChanged(ResourceMonitorSnapshot snapshot)
    {
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() => Render(snapshot)));
    }

    private void Render(ResourceMonitorSnapshot snapshot)
    {
        if (busy) return;
        toggle.Content = snapshot.IsEnabled ? "모니터링 끄기" : "모니터링 켜기";
        toggle.IsEnabled = true;
        MemoryAiStatus ai = session.AiStatus;
        aiToggle.Content = ai.Enabled ? "추세 예측 사용" : "AI 예측 켜기";
        aiToggle.IsEnabled = ai.Enabled || ai.HasModel;
        string method = snapshot.Forecast.PredictedAvailableBytes is not null
            ? snapshot.Forecast.Method switch
            {
                MemoryForecastMethod.AiExperimental => "AI 예측(실험)",
                MemoryForecastMethod.TrendFallback => "추세 예측(대체)",
                _ => "추세 예측"
            }
            : ai.Enabled ? ai.IsLoaded ? "AI 예측(실험)" : "추세 예측(대체)" : "추세 예측";
        aiMode.Text = "예측 방식: " + method +
            (!snapshot.IsEnabled ? " · 모니터링 꺼짐" : snapshot.Forecast.PredictedAvailableBytes is null ? " · 준비 중" : "");
        if (ai.Enabled && !ai.IsLoaded) aiMode.Text += "\n" + ai.Message;
        if (!snapshot.IsEnabled)
        {
            state.Text = snapshot.Error ?? "모니터링이 꺼져 있습니다.";
            current.Text = "—";
            forecast.Text = "—";
            detail.Text = "켜면 10초마다 메모리를 읽고 선택한 방식으로 5분 뒤 여유 메모리를 예측합니다. 창을 닫아도 앱을 종료할 때까지 계속 수집합니다.";
            detail.Foreground = MakeBrush("#52606D");
            RenderProcesses(Array.Empty<ResourceProcessUsage>());
            return;
        }

        state.Text = snapshot.Error is null
            ? "● 모니터링 중"
            : "측정 또는 저장을 확인할 수 없습니다.";
        current.Text = snapshot.LatestSample is { } sample
            ? FormatBytes(sample.AvailablePhysicalBytes)
            : "수집 중…";
        forecast.Text = snapshot.Forecast.PredictedAvailableBytes is { } predicted
            ? FormatBytes(predicted)
            : "준비 중…";
        detail.Text = snapshot.Error ?? snapshot.Forecast.Message;
        if (snapshot.Forecast.WarningThresholdBytes is { } threshold &&
            snapshot.Forecast.Status != MemoryForecastStatus.WarmingUp)
        {
            detail.Text += $"\n경고 기준: 예상 사용 가능 메모리 {FormatBytes(threshold)} 이하";
        }
        detail.Foreground = snapshot.Forecast.Status == MemoryForecastStatus.Risk
            ? MakeBrush("#A83232")
            : MakeBrush("#52606D");
        RenderProcesses(snapshot.TopProcesses);
    }

    private void RenderProcesses(System.Collections.Generic.IReadOnlyList<ResourceProcessUsage> items)
    {
        processes.Children.Clear();
        if (items.Count == 0)
        {
            processes.Children.Add(new TextBlock
            {
                Text = session.IsEnabled ? "표시할 프로세스가 없습니다." : "모니터링을 켜면 표시됩니다.",
                Margin = new Thickness(0, 5, 0, 0),
                FontSize = 12,
                Foreground = MakeBrush("#66727D")
            });
            return;
        }

        foreach (ResourceProcessUsage item in items)
        {
            processes.Children.Add(new DockPanel { Margin = new Thickness(0, 5, 0, 0) }
                .WithText(item.Name, FormatBytes(item.WorkingSetBytes)));
        }
    }

    private static Border MakeMetricCard(string title, TextBlock value, int column)
    {
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = title, FontSize = 12, Foreground = MakeBrush("#66727D") });
        value.Margin = new Thickness(0, 7, 0, 0);
        value.Foreground = MakeBrush("#175EA8");
        body.Children.Add(value);
        var card = MakeCard();
        card.Child = body;
        Grid.SetColumn(card, column);
        return card;
    }

    private static Border MakeCard() => new()
    {
        Background = CardBrush,
        BorderBrush = MakeBrush("#DCE4EB"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(16),
        Margin = new Thickness(0, 0, 0, 12)
    };

    private static string FormatBytes(long bytes) =>
        $"{bytes / 1024d / 1024d / 1024d:0.0} GiB";

    private static Brush MakeBrush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}

internal static class ResourceMonitorLayoutExtensions
{
    public static DockPanel WithText(this DockPanel panel, string name, string value)
    {
        var valueBlock = new TextBlock
        {
            Text = value,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(82, 96, 109)),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        DockPanel.SetDock(valueBlock, Dock.Right);
        panel.Children.Add(valueBlock);
        panel.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(23, 33, 43)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        return panel;
    }
}
