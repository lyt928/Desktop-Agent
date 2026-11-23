using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Win32;

namespace DesktopAgent.Features.Documents;

public sealed class DocumentTemplateConfig
{
    public string TemplateName { get; set; } = string.Empty;
    public string FontFamily { get; set; } = "휴먼명조";
    public double DefaultFontSize { get; set; } = 13.0;
    public double LineSpacingPercent { get; set; } = 130.0;
    public uint TopBottomMarginMm { get; set; } = 15;
    public uint LeftRightMarginMm { get; set; } = 20;
    public bool UseBoxes { get; set; } = true;
    public string BoxBorderColor { get; set; } = "0284C7";
    public string TitleBgColor { get; set; } = "E0F2FE";
    public string SubtitleBgColor { get; set; } = "DCFCE7";
}

public sealed class AiDocumentWindow : DesktopAgent.Appearance.ProductWindow
{
    private static AiDocumentWindow? instance;

    private static string TemplateDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopAgent", "DocumentTemplates");

    private readonly TextBox fontBox;
    private readonly TextBox sizeBox;
    private readonly TextBox lineSpacingBox;
    private readonly TextBox marginBox;
    private readonly TextBox borderBox;
    private readonly TextBlock statusText;

    public static void Open()
    {
        if (instance is not null)
        {
            instance.Activate();
            return;
        }

        var window = instance = new AiDocumentWindow
        {
            Owner = Application.Current.MainWindow
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(instance, window)) instance = null;
        };
        window.Show();
        window.Activate();
    }

    public AiDocumentWindow()
    {
        Title = "AI 문서 관리";
        Width = 620;
        Height = 440;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new Grid { Margin = new Thickness(22) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 좌측: 서식 입력 영역
        var formPanel = new StackPanel();
        formPanel.Children.Add(new TextBlock
        {
            Text = "AI 문서 서식 설정",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 14)
        });

        fontBox = AddField(formPanel, "글꼴:", "휴먼명조");
        sizeBox = AddField(formPanel, "글자 크기 (pt):", "13");
        lineSpacingBox = AddField(formPanel, "줄간격 (%):", "130");
        marginBox = AddField(formPanel, "여백 (상하,좌우 mm):", "15,20");
        borderBox = AddField(formPanel, "경계선 (필요없을 시 공백으로 설정):", "0284C7");

        Grid.SetColumn(formPanel, 0);
        Grid.SetRow(formPanel, 0);
        root.Children.Add(formPanel);

        // 우측: 저장 / 서식 불러오기 / 뒤로 버튼 영역
        var actionPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 34, 0, 0)
        };

        var saveBtn = CreateMenuButton("저장", OnSaveClicked);
        var loadBtn = CreateMenuButton("서식 불러오기", OnLoadClicked);
        var backBtn = CreateMenuButton("뒤로", () => Close());

        actionPanel.Children.Add(saveBtn);
        actionPanel.Children.Add(loadBtn);
        actionPanel.Children.Add(backBtn);

        Grid.SetColumn(actionPanel, 2);
        Grid.SetRow(actionPanel, 0);
        root.Children.Add(actionPanel);

        // 하단 상태 안내
        statusText = new TextBlock
        {
            Text = "서식 값을 입력 후 저장하거나, 저장된 서식을 불러와 문서에 적용하세요.",
            FontSize = 12,
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0)
        };
        Grid.SetColumnSpan(statusText, 3);
        Grid.SetRow(statusText, 1);
        root.Children.Add(statusText);

        Content = root;
    }

    private static TextBox AddField(Panel parent, string label, string defaultValue)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(215) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var textBlock = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        var textBox = new TextBox
        {
            Text = defaultValue,
            Height = 28,
            Padding = new Thickness(6, 3, 6, 3),
            VerticalContentAlignment = VerticalAlignment.Center
        };

        Grid.SetColumn(textBlock, 0);
        Grid.SetColumn(textBox, 1);
        row.Children.Add(textBlock);
        row.Children.Add(textBox);
        parent.Children.Add(row);
        return textBox;
    }

    private static Button CreateMenuButton(string text, Action onClick)
    {
        var btn = DesktopAgent.Appearance.ThemeControls.Button(text, 150, 38);
        btn.Margin = new Thickness(0, 0, 0, 10);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private bool TryBuildConfig(out DocumentTemplateConfig config, out string error)
    {
        config = new DocumentTemplateConfig();
        error = string.Empty;

        string font = fontBox.Text.Trim();
        if (string.IsNullOrEmpty(font))
        {
            error = "글꼴을 입력해 주세요.";
            return false;
        }

        if (!double.TryParse(sizeBox.Text.Trim(), out double size) || size <= 0)
        {
            error = "글자 크기는 0보다 큰 숫자로 입력해 주세요.";
            return false;
        }

        if (!double.TryParse(lineSpacingBox.Text.Trim(), out double lineSpacing) || lineSpacing <= 0)
        {
            error = "줄간격은 0보다 큰 숫자로 입력해 주세요.";
            return false;
        }

        var parts = marginBox.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !uint.TryParse(parts[0], out uint tb) || !uint.TryParse(parts[1], out uint lr))
        {
            error = "여백은 '상하,좌우' 형식의 숫자로 입력해 주세요. (예: 15,20)";
            return false;
        }

        string border = borderBox.Text.Trim().TrimStart('#');
        bool useBoxes = !string.IsNullOrWhiteSpace(border);

        config = new DocumentTemplateConfig
        {
            FontFamily = font,
            DefaultFontSize = size,
            LineSpacingPercent = lineSpacing,
            TopBottomMarginMm = tb,
            LeftRightMarginMm = lr,
            UseBoxes = useBoxes,
            BoxBorderColor = useBoxes ? border : "0284C7"
        };
        return true;
    }

    private void OnSaveClicked()
    {
        if (!TryBuildConfig(out var config, out string error))
        {
            statusText.Text = $"입력 오류: {error}";
            return;
        }

        string? name = PromptTemplateName();
        if (string.IsNullOrWhiteSpace(name)) return;

        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');

        config.TemplateName = name;
        Directory.CreateDirectory(TemplateDir);
        string filePath = Path.Combine(TemplateDir, $"{name}.json");
        File.WriteAllText(filePath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));

        statusText.Text = $"서식 '{name}'이(가) 저장되었습니다.";
    }

    private void OnLoadClicked()
    {
        Directory.CreateDirectory(TemplateDir);
        var files = Directory.GetFiles(TemplateDir, "*.json");
        if (files.Length == 0)
        {
            statusText.Text = "저장된 서식이 없습니다. 먼저 서식을 입력하고 저장해 주세요.";
            return;
        }

        var selectedPath = PromptSelectTemplate(files);
        if (selectedPath is null) return;

        DocumentTemplateConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<DocumentTemplateConfig>(File.ReadAllText(selectedPath));
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            statusText.Text = "서식 파일을 읽는 중 오류가 발생했습니다.";
            return;
        }

        if (config is null) return;

        // 입력창에도 불러온 값 반영
        fontBox.Text = config.FontFamily;
        sizeBox.Text = config.DefaultFontSize.ToString();
        lineSpacingBox.Text = config.LineSpacingPercent.ToString();
        marginBox.Text = $"{config.TopBottomMarginMm},{config.LeftRightMarginMm}";
        borderBox.Text = config.UseBoxes ? config.BoxBorderColor : string.Empty;

        // 적용할 Word 문서 선택 다이얼로그
        var dialog = new OpenFileDialog
        {
            Title = $"[{config.TemplateName}] 서식을 적용할 Word 문서를 선택해 주세요",
            Filter = "Word 문서 (*.docx)|*.docx",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            statusText.Text = $"'{config.TemplateName}' 서식을 불러왔습니다. (파일 선택 취소됨)";
            return;
        }

        string targetFile = dialog.FileName;
        string outputFile = Path.Combine(
            Path.GetDirectoryName(targetFile)!,
            $"{Path.GetFileNameWithoutExtension(targetFile)}_{config.TemplateName}.docx");

        File.Copy(targetFile, outputFile, overwrite: true);

        if (ApplyTemplateToWord(outputFile, config, out string applyError))
        {
            statusText.Text = $"적용 완료: {Path.GetFileName(outputFile)}";
            MessageBox.Show(this, $"서식 적용이 완료되었습니다.\n저장 경로:\n{outputFile}", "AI 문서 관리",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            statusText.Text = $"적용 실패: {applyError}";
        }
    }

    private string? PromptTemplateName()
    {
        string? result = null;
        var dlg = new Window
        {
            Title = "서식 저장",
            Width = 360,
            Height = 180,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = this
        };

        var stack = new StackPanel { Margin = new Thickness(18) };
        stack.Children.Add(new TextBlock
        {
            Text = "저장하실 서식의 이름을 입력하십쇼.",
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var input = new TextBox { Height = 28, Padding = new Thickness(6, 3, 6, 3) };
        stack.Children.Add(input);

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };

        var okBtn = new Button { Content = "완료", Width = 76, Height = 28, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text)) return;
            result = input.Text.Trim();
            dlg.DialogResult = true;
        };

        var cancelBtn = new Button { Content = "취소", Width = 76, Height = 28, IsCancel = true };
        btnPanel.Children.Add(okBtn);
        btnPanel.Children.Add(cancelBtn);
        stack.Children.Add(btnPanel);

        dlg.Content = stack;
        input.Focus();
        return dlg.ShowDialog() == true ? result : null;
    }

    private string? PromptSelectTemplate(string[] jsonFiles)
    {
        string? selectedPath = null;
        var dlg = new Window
        {
            Title = "서식 불러오기",
            Width = 580,
            Height = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = this
        };

        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var label = new TextBlock
        {
            Text = "적용할 서식을 선택하세요.",
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 8)
        };
        Grid.SetRow(label, 0);
        grid.Children.Add(label);

        var listBox = new ListBox { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var file in jsonFiles)
        {
            string baseName = Path.GetFileNameWithoutExtension(file);
            string displayText = baseName;

            try
            {
                var cfg = JsonSerializer.Deserialize<DocumentTemplateConfig>(File.ReadAllText(file));
                if (cfg is not null)
                {
                    string borderSummary = cfg.UseBoxes ? cfg.BoxBorderColor : "없음";
                    displayText = $"{baseName} (글꼴:{cfg.FontFamily}, {cfg.DefaultFontSize}pt, 줄간격:{cfg.LineSpacingPercent}%, 여백:{cfg.TopBottomMarginMm},{cfg.LeftRightMarginMm}, 경계선:{borderSummary})";
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // 손상되거나 형식이 다른 json이 있어도 목록은 깨지지 않고 이름만 표시
            }

            listBox.Items.Add(new ListBoxItem
            {
                Content = displayText,
                Tag = file
            });
        }
        if (listBox.Items.Count > 0) listBox.SelectedIndex = 0;
        Grid.SetRow(listBox, 1);
        grid.Children.Add(listBox);

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var selectBtn = new Button { Content = "선택", Width = 76, Height = 28, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        selectBtn.Click += (_, _) =>
        {
            if (listBox.SelectedItem is ListBoxItem item && item.Tag is string path)
            {
                selectedPath = path;
                dlg.DialogResult = true;
            }
        };
        listBox.MouseDoubleClick += (_, _) =>
        {
            if (listBox.SelectedItem is ListBoxItem item && item.Tag is string path)
            {
                selectedPath = path;
                dlg.DialogResult = true;
            }
        };

        var cancelBtn = new Button { Content = "취소", Width = 76, Height = 28, IsCancel = true };
        btnPanel.Children.Add(selectBtn);
        btnPanel.Children.Add(cancelBtn);
        Grid.SetRow(btnPanel, 2);
        grid.Children.Add(btnPanel);

        dlg.Content = grid;
        return dlg.ShowDialog() == true ? selectedPath : null;
    }

    private static bool ApplyTemplateToWord(string filePath, DocumentTemplateConfig template, out string error)
    {
        error = string.Empty;
        try
        {
            using var doc = WordprocessingDocument.Open(filePath, true);
            var body = doc.MainDocumentPart?.Document?.Body;
            if (body is null)
            {
                error = "문서 본문을 찾을 수 없습니다.";
                return false;
            }

            uint topBottomDxa = (uint)(template.TopBottomMarginMm * 56.7);
            uint leftRightDxa = (uint)(template.LeftRightMarginMm * 56.7);

            var sectionProps = body.Elements<SectionProperties>().FirstOrDefault() ?? body.AppendChild(new SectionProperties());

            var pageMargin = sectionProps.Elements<PageMargin>().FirstOrDefault() ?? sectionProps.AppendChild(new PageMargin());
            pageMargin.Top = new Int32Value((int)topBottomDxa);
            pageMargin.Bottom = new Int32Value((int)topBottomDxa);
            pageMargin.Left = new UInt32Value(leftRightDxa);
            pageMargin.Right = new UInt32Value(leftRightDxa);

            // 경계선 값이 있을 때만 외곽선 및 박스 스타일 적용
            if (template.UseBoxes)
            {
                var pageBorders = sectionProps.Elements<PageBorders>().FirstOrDefault() ?? sectionProps.AppendChild(new PageBorders());
                pageBorders.TopBorder = new TopBorder { Val = BorderValues.Single, Size = 6, Space = 0, Color = template.BoxBorderColor };
                pageBorders.BottomBorder = new BottomBorder { Val = BorderValues.Single, Size = 6, Space = 0, Color = template.BoxBorderColor };
                pageBorders.LeftBorder = new LeftBorder { Val = BorderValues.Single, Size = 6, Space = 0, Color = template.BoxBorderColor };
                pageBorders.RightBorder = new RightBorder { Val = BorderValues.Single, Size = 6, Space = 0, Color = template.BoxBorderColor };
            }
            else
            {
                sectionProps.RemoveAllChildren<PageBorders>();
            }

            foreach (var run in body.Descendants<Run>())
            {
                var rPr = run.RunProperties ??= new RunProperties();
                rPr.RunFonts = new RunFonts { Ascii = template.FontFamily, EastAsia = template.FontFamily };
                rPr.FontSize = new FontSize { Val = (template.DefaultFontSize * 2).ToString() };
            }

            string lineValue = ((int)(240.0 * (template.LineSpacingPercent / 100.0))).ToString();
            foreach (var para in body.Descendants<Paragraph>())
            {
                var pPr = para.ParagraphProperties ??= new ParagraphProperties();
                pPr.SpacingBetweenLines = new SpacingBetweenLines
                {
                    Line = lineValue,
                    LineRule = LineSpacingRuleValues.Auto,
                    Before = "0",
                    After = "40"
                };
            }

            if (template.UseBoxes)
            {
                var titlePara = body.Elements<Paragraph>().FirstOrDefault(p => p.InnerText.Contains("헤드라인 M, 22p"));
                if (titlePara != null)
                {
                    var pPr = titlePara.ParagraphProperties ??= new ParagraphProperties();
                    pPr.Justification = new Justification { Val = JustificationValues.Center };
                    pPr.Indentation = new Indentation { Left = "180", Right = "180" };
                    pPr.Shading = new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = template.TitleBgColor };
                    pPr.ParagraphBorders = new ParagraphBorders(
                        new TopBorder { Val = BorderValues.Single, Size = 6, Space = 4, Color = template.BoxBorderColor },
                        new BottomBorder { Val = BorderValues.Single, Size = 6, Space = 4, Color = template.BoxBorderColor },
                        new LeftBorder { Val = BorderValues.Single, Size = 6, Space = 4, Color = template.BoxBorderColor },
                        new RightBorder { Val = BorderValues.Single, Size = 6, Space = 4, Color = template.BoxBorderColor }
                    );
                }

                var subPara = body.Elements<Paragraph>().FirstOrDefault(p => p.InnerText.Contains("중고딕, 15p, 글상자 연녹색"));
                if (subPara != null)
                {
                    var pPr = subPara.ParagraphProperties ??= new ParagraphProperties();
                    pPr.Justification = new Justification { Val = JustificationValues.Center };
                    pPr.Indentation = new Indentation { Left = "180", Right = "180" };
                    pPr.Shading = new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = template.SubtitleBgColor };
                    pPr.ParagraphBorders = new ParagraphBorders(
                        new TopBorder { Val = BorderValues.Double, Size = 12, Space = 4, Color = "16A34A" },
                        new BottomBorder { Val = BorderValues.Double, Size = 12, Space = 4, Color = "16A34A" },
                        new LeftBorder { Val = BorderValues.Double, Size = 12, Space = 4, Color = "16A34A" },
                        new RightBorder { Val = BorderValues.Double, Size = 12, Space = 4, Color = "16A34A" }
                    );
                }
            }

            doc.MainDocumentPart?.Document?.Save();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}