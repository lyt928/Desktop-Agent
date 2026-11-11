using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopAgent.Appearance;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed partial class ResourceMonitorWindow : ProductWindow
{
    private readonly ResourceMonitorSession session;
    private readonly TextBlock state = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock current = new() { FontSize = 26, FontWeight = FontWeights.Bold };
    private readonly TextBlock forecast = new() { FontSize = 26, FontWeight = FontWeights.Bold };
    private readonly TextBlock cpuValue = new() { FontSize = 26, FontWeight = FontWeights.Bold, Foreground = AppTheme.Brush("accent-text") };
    private readonly TextBlock cpuDetail = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock advice = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 10) };
    private readonly TextBlock actionStatus = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detail = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel processes = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel cpuProcesses = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button toggle = new() { MinWidth = 150, Padding = new Thickness(14, 8, 14, 8) };
    private bool busy;

    public ResourceMonitorWindow(ResourceMonitorSession session, CharacterWindow character)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        ArgumentNullException.ThrowIfNull(character);
        Owner = character;
        Title = "리소스 모니터링";
        Width = Math.Min(940, SystemParameters.WorkArea.Width - 40);
        Height = Math.Min(790, SystemParameters.WorkArea.Height - 90);
        MinWidth = 540;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildDashboard();
        session.SnapshotChanged += OnSnapshotChanged;
        Closed += (_, _) => session.SnapshotChanged -= OnSnapshotChanged;
        Render(session.Snapshot);
    }
    private void OpenTaskManager()
    {
        try
        {
            string path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Taskmgr.exe");
            using var launched = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            actionStatus.Text = launched is null ? "작업 관리자가 열렸는지 확인해 주세요." : "작업 관리자에서 사용량과 진행 중인 작업을 확인해 주세요.";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or System.IO.IOException or System.Security.SecurityException)
        { actionStatus.Text = "작업 관리자를 열지 못했어요. Ctrl+Shift+Esc로 직접 열어 주세요."; }
    }

    private async System.Threading.Tasks.Task ToggleAsync()
    {
        if (busy) return;
        busy = true;
        SetControlsEnabled(false);
        actionStatus.Text = "설정을 적용하고 있어요…";
        try
        {
            await session.SetEnabledAsync(!session.IsEnabled);
            actionStatus.Text = "";
        }
        catch (Exception)
        {
            actionStatus.Text = "설정을 저장하거나 수집을 시작하지 못했어요. 현재 상태를 확인한 뒤 다시 시도해 주세요.";
        }
        finally
        {
            busy = false;
            SetControlsEnabled(true);
            toggle.Content = session.IsEnabled ? "모니터링 끄기" : "모니터링 켜기";
            Render(session.Snapshot);
        }
    }

    private void SetControlsEnabled(bool value) => toggle.IsEnabled = value;

    private void OnSnapshotChanged(ResourceMonitorSnapshot snapshot)
    {
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() => Render(snapshot)));
    }

    private void Render(ResourceMonitorSnapshot snapshot)
    {
        if (busy) return;
        RenderDashboardState(snapshot);
        toggle.Content = snapshot.IsEnabled ? "모니터링 끄기" : "모니터링 켜기";
        toggle.IsEnabled = true;
        if (!snapshot.IsEnabled)
        {
            state.Text = snapshot.Error ?? "모니터링이 꺼져 있습니다.";
            current.Text = "—";
            forecast.Text = "—";
            cpuValue.Text = "—";
            cpuDetail.Text = "모니터링을 켜면 CPU 사용률을 측정합니다.";
            advice.Text = snapshot.ActionAdvice;
            detail.Text = "켜면 10초마다 RAM·CPU를 측정합니다. RAM의 5분 뒤 여유 예측과 CPU의 지속 부하를 확인해요. 창을 닫아도 앱 실행 중 계속 수집합니다.";
            detail.Foreground = AppTheme.Brush("muted");
            RenderProcesses(Array.Empty<ResourceProcessUsage>(), processes, false);
            RenderProcesses(Array.Empty<ResourceProcessUsage>(), cpuProcesses, true);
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
        cpuValue.Text = snapshot.Cpu.UsagePercent is { } cpu ? $"{cpu:0.0}%" : "—";
        cpuDetail.Text = snapshot.Cpu.Message;
        cpuDetail.Foreground = snapshot.Cpu.Status == CpuLoadStatus.SustainedHigh ? AppTheme.Brush("danger") : AppTheme.Brush("muted");
        advice.Text = snapshot.ActionAdvice;
        detail.Text = snapshot.Error ?? snapshot.Forecast.Message;
        if (snapshot.Forecast.WarningThresholdBytes is { } threshold &&
            snapshot.Forecast.Status != MemoryForecastStatus.WarmingUp)
        {
            detail.Text += $"\n경고 기준: 예상 사용 가능 메모리 {FormatBytes(threshold)} 이하";
        }
        detail.Foreground = snapshot.Forecast.Status == MemoryForecastStatus.Risk
            ? AppTheme.Brush("danger")
            : AppTheme.Brush("muted");
        RenderProcesses(snapshot.TopProcesses, processes, false);
        RenderProcesses(snapshot.TopCpuProcesses, cpuProcesses, true);
    }

    private void RenderProcesses(System.Collections.Generic.IReadOnlyList<ResourceProcessUsage> items, StackPanel panel, bool cpu)
    {
        panel.Children.Clear();
        if (items.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = session.IsEnabled ? cpu ? "다음 측정값을 기다리거나 접근 가능한 CPU 사용량을 확인하고 있어요." : "표시할 프로세스가 없습니다." : "모니터링을 켜면 표시됩니다.",
                Margin = new Thickness(0, 5, 0, 0),
                FontSize = 12,
                Foreground = AppTheme.Brush("muted")
            });
            return;
        }

        foreach (ResourceProcessUsage item in items)
        {
            panel.Children.Add(ProcessRow(item, cpu));
        }
    }

    private static string FormatBytes(long bytes) =>
        $"{bytes / 1024d / 1024d / 1024d:0.0} GiB";
}
