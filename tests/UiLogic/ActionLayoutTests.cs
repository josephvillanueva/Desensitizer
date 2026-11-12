using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Desensitizer;

static class ActionLayoutTests
{
    public static void RunWindow(MainWindow window, Action<string,bool,string?> check)
    {
        var originalWidth=window.Width;
        var originalState=window.WindowState;
        var originalScale=TextScaling.Percent;
        var footer=(Border)window.FindName("ExportFooter");
        var actions=(WrapPanel)window.FindName("ExportActions");
        var buttons=new[]{"ExportGuidanceButton","RehydrateButton","DesensitizeButton"}
            .Select(name=>(Button)window.FindName(name)).ToArray();
        try
        {
            window.WindowState=WindowState.Normal;
            foreach(var scale in new[]{100,150})
            foreach(var width in new[]{1280d,1040d})
            {
                window.Width=width;
                TextScaling.SetPercent(scale);
                window.UpdateLayout();
                var boxes=buttons.Select(b=>b.TransformToAncestor(footer)
                    .TransformBounds(new Rect(b.RenderSize))).ToArray();
                var label=$"action layout: {width:0}px at {scale}% ";
                check(label+"all action buttons fit inside the footer",boxes.All(b=>
                    b.Width>0&&b.Height>=36&&b.Left>=0&&b.Top>=0&&
                    b.Right<=footer.ActualWidth+0.5&&b.Bottom<=footer.ActualHeight+0.5),null);
                check(label+"buttons do not overlap",!boxes.SelectMany((a,i)=>boxes.Skip(i+1)
                    .Select(b=>Rect.Intersect(a,b))).Any(r=>!r.IsEmpty&&r.Width>0.5&&r.Height>0.5),null);
                check(label+"buttons in each row share their top and bottom edges",boxes.All(a=>boxes
                    .Where(b=>Math.Abs(a.Top-b.Top)<0.5)
                    .All(b=>Math.Abs(a.Bottom-b.Bottom)<0.5)),null);
                var needed=buttons.Sum(b=>b.DesiredSize.Width);
                if(needed<=actions.ActualWidth+0.5)
                    check(label+"available width keeps all three controls in one aligned row",
                        boxes.Max(b=>b.Top)-boxes.Min(b=>b.Top)<0.5,null);
                else
                    check(label+"insufficient width wraps complete controls onto another row",
                        boxes.Max(b=>b.Top)-boxes.Min(b=>b.Top)>=36,null);
                var guidance=(TextBlock)window.FindName("ExportHelpText");
                var status=guidance.TransformToAncestor(footer).TransformBounds(new Rect(guidance.RenderSize));
                check(label+"guidance stays above the complete action group",status.Bottom<=boxes.Min(b=>b.Top),null);
                var previewFolder=Environment.GetEnvironmentVariable("DESENSITIZER_ACTION_LAYOUT_PREVIEW");
                if(scale==150&&!string.IsNullOrWhiteSpace(previewFolder))
                {
                    Directory.CreateDirectory(previewFolder);
                    var size=new Size(footer.ActualWidth,footer.ActualHeight);
                    var visual=new DrawingVisual();
                    using(var context=visual.RenderOpen())
                    {
                        // The real footer sits on its white card. Render that
                        // inherited surface too, rather than a transparent PNG.
                        context.DrawRectangle(Brushes.White,null,new Rect(size));
                        context.DrawRectangle(new VisualBrush(footer),null,new Rect(size));
                    }
                    var bitmap=new RenderTargetBitmap((int)Math.Ceiling(size.Width),(int)Math.Ceiling(size.Height),96,96,PixelFormats.Pbgra32);
                    bitmap.Render(visual);
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var output=File.Create(Path.Combine(previewFolder,$"footer-{width:0}-{scale}.png"));png.Save(output);
                }
            }
            check("action layout: primary export stays last in visual and keyboard order",
                actions.Children.OfType<Button>().SequenceEqual(buttons),null);
        }
        finally
        {
            TextScaling.SetPercent(originalScale);
            window.Width=originalWidth;
            window.WindowState=originalState;
            window.UpdateLayout();
        }
    }
}
