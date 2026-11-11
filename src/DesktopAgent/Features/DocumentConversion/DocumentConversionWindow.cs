using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DesktopAgent.Appearance;
using Microsoft.Win32;

namespace DesktopAgent.Features.DocumentConversion;

internal sealed class DocumentConversionWindow : ProductWindow
{
    private static DocumentConversionWindow? current;
    private readonly TextBlock fileName = Label("아직 선택한 파일이 없어요", 16, "ink");
    private readonly TextBlock filePath = Label("PDF·HWP·DOCX 파일을 선택해 주세요.");
    private readonly TextBlock status = Label("파일을 선택하면 변환을 시작할 수 있어요.");
    private readonly Button select = Button("파일 선택");
    private readonly Button convert = Button("변환하기");
    private readonly ComboBox target = new() { MinWidth = 200, MinHeight = 38, IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock route = Label("파일 형식을 자동으로 인식해요.");
    private readonly Button open = Button("결과 파일 열기");
    private readonly Button folder = Button("저장 폴더 열기");
    private readonly ProgressBar progress = new() { Height = 4, IsIndeterminate = true, Visibility = Visibility.Collapsed };
    private string? source;
    private string? result;
    private bool busy;

    private DocumentConversionWindow()
    {
        Title = "문서 변환기";
        Width = Math.Min(660, SystemParameters.WorkArea.Width - 32);
        Height = Math.Min(610, SystemParameters.WorkArea.Height - 90);
        MinWidth = 420; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var body = new StackPanel { Margin = new Thickness(24, 4, 24, 24) };
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var subtitle = Label("파일을 선택하면 가능한 변환 형식을 알려드려요. 원본은 그대로 보관해요.");
        subtitle.Margin = new Thickness(0, 8, 0, 20); body.Children.Add(subtitle);
        var file = new StackPanel();
        file.Children.Add(Label("01  변환할 문서", 12, "accent-text", true));
        fileName.Margin = new Thickness(0, 10, 0, 6); file.Children.Add(fileName);
        filePath.Margin = new Thickness(0, 0, 0, 16); file.Children.Add(filePath);
        select.HorizontalAlignment = HorizontalAlignment.Left;
        file.Children.Add(select); body.Children.Add(Card(file));
        var output = new StackPanel();
        output.Children.Add(Label("02  변환할 형식", 12, "accent-text", true));
        target.Margin = new Thickness(0, 10, 0, 6); output.Children.Add(target);
        output.Children.Add(route);
        var description = Label("변환 버튼을 누르면 저장 위치를 선택할 수 있어요.");
        description.Margin = new Thickness(0, 10, 0, 14); output.Children.Add(description);
        convert.HorizontalAlignment = HorizontalAlignment.Left;
        convert.IsEnabled = false; output.Children.Add(convert);
        progress.Margin = new Thickness(0, 14, 0, 0); output.Children.Add(progress);
        status.Margin = new Thickness(0, 12, 0, 0); output.Children.Add(status);
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        open.IsEnabled = folder.IsEnabled = false;
        open.Margin = new Thickness(0, 0, 8, 6); folder.Margin = new Thickness(0, 0, 0, 6);
        actions.Children.Add(open); actions.Children.Add(folder); output.Children.Add(actions);
        body.Children.Add(Card(output));
        body.Children.Add(Label("PDF 변환에는 Microsoft Word, HWP 관련 변환에는 한컴오피스 한글이 필요해요. PDF는 텍스트 문서를 지원하며 OCR은 포함하지 않아요. 표·글꼴·배치는 달라질 수 있어요.", 12));
        target.SelectionChanged += (_, _) => {
            if (source is null || target.SelectedItem is not ComboBoxItem item) return;
            route.Text = $"{Path.GetExtension(source).TrimStart('.').ToUpperInvariant()} → {((string)item.Tag).ToUpperInvariant()}";
            result = null; open.IsEnabled = folder.IsEnabled = false;
            status.Text = "준비됐어요. 변환하기를 눌러 주세요.";
        };
        select.Click += (_, _) => SelectFile();
        convert.Click += async (_, _) => await ConvertAsync();
        open.Click += (_, _) => OpenResult(false);
        folder.Click += (_, _) => OpenResult(true);
        Closed += (_, _) => current = null;
    }

    internal static void Open()
    {
        if (current is null) { current = new DocumentConversionWindow(); current.Show(); }
        else { if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal; current.Activate(); }
    }

    private void SelectFile()
    {
        var dialog = new OpenFileDialog { Title = "변환할 파일 선택", Filter = "문서 파일 (*.pdf;*.hwp;*.docx)|*.pdf;*.hwp;*.docx", Multiselect = false, CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        string format;
        try { format = DocumentConverter.DetectFormat(dialog.FileName); }
        catch (Exception error)
        {
            source = result = null;
            target.Items.Clear(); target.IsEnabled = convert.IsEnabled = open.IsEnabled = folder.IsEnabled = false;
            fileName.Text = "파일을 다시 선택해 주세요."; filePath.Text = "PDF·HWP·DOCX 파일을 선택해 주세요.";
            route.Text = "파일 형식을 자동으로 인식해요.";
            status.Text = error is InvalidOperationException ? error.Message : "파일 형식을 읽지 못했어요. 파일이 손상되었거나 사용 중인지 확인해 주세요.";
            return;
        }
        source = dialog.FileName; result = null;
        target.Items.Clear();
        foreach (string extension in format == "pdf" ? new[] { "docx", "hwp" } : format == "hwp" ? new[] { "docx" } : new[] { "hwp" })
            target.Items.Add(new ComboBoxItem { Content = extension == "docx" ? "워드 문서 (.docx)" : "한글 문서 (.hwp)", Tag = extension });
        target.IsEnabled = true; target.SelectedIndex = 0;
        fileName.Text = Path.GetFileName(source); filePath.Text = source;
        convert.IsEnabled = true; open.IsEnabled = folder.IsEnabled = false;
        status.Text = "준비됐어요. 변환하기를 눌러 주세요.";
    }

    private async Task ConvertAsync()
    {
        if (busy || source is null || target.SelectedItem is not ComboBoxItem item) return;
        string format = (string)item.Tag;
        string extension = "." + format;
        var dialog = new SaveFileDialog { Title = "변환 파일 저장 위치", Filter = format == "docx" ? "워드 문서 (*.docx)|*.docx" : "한글 문서 (*.hwp)|*.hwp", DefaultExt = extension, AddExtension = true,
            FileName = Path.GetFileNameWithoutExtension(source) + extension, InitialDirectory = Path.GetDirectoryName(source), OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        bool overwrite = File.Exists(dialog.FileName); // Existing file was approved by the save dialog.
        busy = true; select.IsEnabled = target.IsEnabled = convert.IsEnabled = open.IsEnabled = folder.IsEnabled = false;
        result = null; progress.Visibility = Visibility.Visible;
        status.Text = "변환 중이에요. Word·한글에 확인창이 뜨면 확인해 주세요. 문서 크기에 따라 시간이 걸릴 수 있어요.";
        try
        {
            await DocumentConverter.ConvertAsync(source, format, dialog.FileName, overwrite);
            result = dialog.FileName;
            status.Text = "변환 파일을 저장했어요. 결과를 열어 서식과 내용을 확인해 주세요.\n" + result;
        }
        catch (Exception error)
        {
            status.Text = error is InvalidOperationException ? error.Message :
                "변환하지 못했어요. Word·한글의 확인창·제품 인증 상태, 문서 암호, 저장 폴더 권한을 확인해 주세요. 원본은 변경하지 않았어요.";
        }
        finally
        {
            busy = false; select.IsEnabled = target.IsEnabled = convert.IsEnabled = true;
            open.IsEnabled = folder.IsEnabled = result is not null;
            progress.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenResult(bool directory)
    {
        if (result is null) return;
        try
        {
            string path = directory ? Path.GetDirectoryName(result)! : result;
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception) { status.Text = "열지 못했어요. 저장 경로에서 파일을 직접 확인해 주세요.\n" + result; }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (busy) { e.Cancel = true; status.Text = "변환 중에는 창을 닫을 수 없어요. Word·한글의 확인창을 처리하거나 취소해 주세요."; return; }
        base.OnClosing(e);
    }

    private static TextBlock Label(string text, double size = 13, string role = "muted", bool bold = false)
    {
        var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Theme." + role);
        return label;
    }
    private static Button Button(string text) => new() { Content = text, Padding = new Thickness(16, 9, 16, 9), MinHeight = 38 };
    private static Border Card(UIElement child)
    {
        var card = new Border { Child = child, CornerRadius = new CornerRadius(16), Padding = new Thickness(20),
            Margin = new Thickness(0, 0, 0, 14), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "Theme.field");
        card.SetResourceReference(Border.BorderBrushProperty, "Theme.edge");
        return card;
    }
}
