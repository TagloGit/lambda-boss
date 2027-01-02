using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Folding;

using LambdaBoss.FormulaBar.Editor;

using Xunit;

namespace LambdaBoss.Tests;

public class LongLineTextTests
{
    private const string Inside = "LAMBDA(x,\n    x+1\n)";

    [Fact]
    public void ALongLineWithAFoldOverSeveralLines_IsDrawnToItsEnd() => OnWindowThread(() =>
    {
        var head = "=" + string.Concat(Enumerable.Repeat("SUM(A1)+", 60));
        var text = head + Inside + "+MMMMMMMMMM";
        var (whole, _) = Draw(text, head.Length);
        var (without, _) = Draw(text.Substring(0, text.Length - 10), head.Length);
        Assert.True(without > 1000, $"the head is drawn ({without})");
        Assert.True(whole > without + 100, $"so is what follows the fold ({without}, {whole})");
    });

    [Fact]
    public void ALineMadeShortByItsFold_IsLeftToTheEditor() => OnWindowThread(() =>
    {
        var (ink, takes) = Draw("=1+" + "SUM(" + new string('1', 600) + ",\n2)+A1", 3, fold: 606);
        Assert.False(takes);
        Assert.True(ink > 20, $"{ink}");
    });

    /// <summary>Pixels with ink, and whether the long-line layer drew the first line.</summary>
    private static (int Ink, bool Takes) Draw(string text, int foldAt, int fold = 0)
    {
        var editor = new TextEditor { FontFamily = new FontFamily("Consolas"), FontSize = 13, Foreground = Brushes.Black, Text = text };
        // Outside a window the editor has no template, so its text view is laid out by itself. It wraps.
        var view = editor.TextArea.TextView;
        TextElement.SetFontFamily(view, editor.FontFamily);
        TextElement.SetFontSize(view, editor.FontSize);
        TextElement.SetForeground(view, editor.Foreground);
        var colorizer = new FormulaColorizer();
        view.LineTransformers.Add(colorizer);
        LongLineText.Attach(editor, colorizer);
        var folding = FoldingManager.Install(editor.TextArea).CreateFolding(foldAt, foldAt + (fold > 0 ? fold : Inside.Length));
        folding.Title = "...";
        folding.IsFolded = true;
        var size = new Size(900, 200);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        var picture = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(view);
        var pixels = new int[(int)(size.Width * size.Height)];
        picture.CopyPixels(pixels, (int)size.Width * 4, 0);
        return (pixels.Count(p => p >>> 24 > 128), colorizer.LongLines!.Takes(view.VisualLines[0]));
    }

    private static void OnWindowThread(Action test)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failed = ex;
            }
            finally
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed is not null)
            throw new InvalidOperationException(failed.Message, failed);
    }
}
