using System.Windows;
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
        var editor = new TextEditor
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            WordWrap = true,
            Background = Brushes.White,
            Foreground = Brushes.Black,
            Text = text
        };
        var colorizer = new FormulaColorizer();
        editor.TextArea.TextView.LineTransformers.Add(colorizer);
        LongLineText.Attach(editor, colorizer);
        var folding = FoldingManager.Install(editor.TextArea).CreateFolding(foldAt, foldAt + (fold > 0 ? fold : Inside.Length));
        folding.Title = "...";
        folding.IsFolded = true;
        var size = new Size(900, 200);
        editor.Measure(size);
        editor.Arrange(new Rect(size));
        editor.UpdateLayout();
        var picture = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(editor);
        var pixels = new int[(int)(size.Width * size.Height)];
        picture.CopyPixels(pixels, (int)size.Width * 4, 0);
        var line = editor.TextArea.TextView.VisualLines[0];
        return (pixels.Count(p => (p & 0xFF) + (p >> 8 & 0xFF) + (p >> 16 & 0xFF) < 600 && p >>> 24 == 255), colorizer.LongLines!.Takes(line));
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
