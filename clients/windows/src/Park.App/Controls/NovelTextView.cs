using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Park.App.Theme;
using Park.Core.Configuration;
using Park.Core.Models;
using Windows.Foundation;

namespace Park.App.Controls;

internal sealed class NovelTextView : UserControl
{
    private sealed record Paragraph(TextBlock Block, Run Run, int Start, int Length, int Column);
    private readonly List<Paragraph> paragraphs = [];
    private readonly ScrollViewer viewer = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Action<int> save;
    private int offset;
    private int column;
    private double restoredPixels;
    private bool restoring = true;

    internal NovelTextView(TextChapterData chapter, bool twoColumns, int savedOffset, Action<int> save)
    {
        this.save = save;
        offset = Math.Clamp(savedOffset, 0, chapter.FullText.Length);
        var columns = twoColumns && chapter.Paragraphs.Count >= 4 ? 2 : 1;
        var layout = new Grid { ColumnSpacing = 40, HorizontalAlignment = HorizontalAlignment.Stretch };
        var stacks = new List<StackPanel>();
        for (var i = 0; i < columns; i++)
        {
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            var stack = new StackPanel { Spacing = AppSettings.Instance.NovelParagraphGap };
            if (columns == 1) { stack.MaxWidth = 720; stack.HorizontalAlignment = HorizontalAlignment.Center; }
            int index = i;
            PointerEventHandler selectColumn = (_, _) => column = index;
            stack.AddHandler(PointerPressedEvent, selectColumn, true);
            stack.AddHandler(PointerWheelChangedEvent, selectColumn, true);
            Grid.SetColumn(stack, i);
            layout.Children.Add(stack);
            stacks.Add(stack);
        }

        var settings = AppSettings.Instance;
        var half = (chapter.Paragraphs.Count + 1) / 2;
        int start = 0;
        for (var i = 0; i < chapter.Paragraphs.Count; i++)
        {
            var text = chapter.Paragraphs[i];
            var run = new Run { Text = text };
            var block = new TextBlock
            {
                FontFamily = settings.NovelFont switch {
                    "monospace" => new FontFamily("Consolas"),
                    "serif" => ParkTheme.SerifFont,
                    _ => ParkTheme.SansFont
                },
                FontSize = settings.NovelFontSize, LineHeight = settings.NovelFontSize * settings.NovelLineHeight,
                CharacterSpacing = (int)Math.Round(settings.NovelLetterSpacing * 1000 / settings.NovelFontSize),
                FontWeight = settings.NovelBold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                TextAlignment = settings.NovelJustify ? TextAlignment.Justify : TextAlignment.DetectFromContent,
                Foreground = ParkTheme.Current.OnSurface,
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
            };
            if (settings.NovelIndent) block.Inlines.Add(new Run { Text = "　　" });
            block.Inlines.Add(run);
            var index = columns == 2 && i >= half ? 1 : 0;
            stacks[index].Children.Add(block);
            paragraphs.Add(new Paragraph(block, run, start, text.Length, index));
            start += text.Length + 2;
        }

        viewer.Content = layout;
        Content = viewer;
        Loaded += (_, _) => Restore();
        SizeChanged += (_, _) => { if (IsLoaded) Restore(); };
        viewer.ViewChanged += (_, args) => { if (!args.IsIntermediate) SavePosition(); };
    }

    internal (int Start, string Quote)? SelectedRange()
    {
        foreach (var paragraph in paragraphs)
        {
            var selected = paragraph.Block.SelectedText;
            if (string.IsNullOrEmpty(selected)) continue;
            int delta = paragraph.Block.SelectionStart.Offset - paragraph.Run.ContentStart.Offset;
            int first = Math.Clamp(delta, 0, paragraph.Length);
            int last = Math.Clamp(delta + selected.Length, first, paragraph.Length);
            if (last > first) return (paragraph.Start + first, paragraph.Run.Text[first..last]);
        }
        return null;
    }

    // 使用真实排版得到的行位置，缩进与段间分隔符各自只计算一次。
    private static Rect LineBounds(Paragraph paragraph, int index)
    {
        var local = Math.Clamp(index, 0, paragraph.Length);
        if (local > 0 && local < paragraph.Length && char.IsLowSurrogate(paragraph.Run.Text[local])) local--;
        var point = paragraph.Run.ContentStart.GetPositionAtOffset(local, LogicalDirection.Forward);
        return point?.GetCharacterRect(LogicalDirection.Forward) ?? new Rect();
    }

    private static double LineMidpoint(Paragraph paragraph, int index)
    {
        var bounds = LineBounds(paragraph, index);
        return bounds.Y + bounds.Height / 2;
    }

    private double Top(Paragraph paragraph) =>
        paragraph.Block.TransformToVisual(viewer).TransformPoint(new Point()).Y + viewer.VerticalOffset;

    private void Restore()
    {
        if (paragraphs.Count == 0 || viewer.ViewportHeight <= 0) return;
        restoring = true;
        UpdateLayout();
        var paragraph = paragraphs.LastOrDefault(p => p.Start <= offset) ?? paragraphs[0];
        column = paragraph.Column;
        restoredPixels = Math.Clamp(Top(paragraph) + LineBounds(paragraph, offset - paragraph.Start).Y, 0, viewer.ScrollableHeight);
        viewer.ChangeView(null, restoredPixels, null, true);
        restoring = false;
    }

    private void SavePosition()
    {
        if (restoring || !IsLoaded || Math.Abs(viewer.VerticalOffset - restoredPixels) < 1) return;
        // 段尾仅剩一条像素时，恢复该行会让读者倒退一行。以首个仍可辨读的行中点作为锚点。
        var paragraph = paragraphs.FirstOrDefault(p =>
            p.Column == column && Top(p) + p.Block.ActualHeight > viewer.VerticalOffset &&
            LineMidpoint(p, p.Length - 1) + Top(p) >= viewer.VerticalOffset) ??
            paragraphs.LastOrDefault(p => p.Column == column);
        if (paragraph == null) return;
        var y = viewer.VerticalOffset - Top(paragraph);
        // 在可见行的上缘找第一个 UTF-16 位置。同一行内不随指针水平位置漂移。
        int low = 0, high = paragraph.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (LineMidpoint(paragraph, middle) < y) low = middle + 1;
            else high = middle;
        }
        if (low > 0 && low < paragraph.Length && char.IsLowSurrogate(paragraph.Run.Text[low])) low--;
        int next = paragraph.Start + low;
        if (column == paragraphs[^1].Column && viewer.ScrollableHeight > 0 && viewer.VerticalOffset >= viewer.ScrollableHeight - 1)
            next = paragraphs[^1].Start + paragraphs[^1].Length;
        restoredPixels = viewer.VerticalOffset;
        if (next == offset) return;
        offset = next;
        save(next);
    }
}
