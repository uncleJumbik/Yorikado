using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Yorikado;

partial class Shell
{
    // One shared vector master for the home artwork and the smaller library covers.
    private const double KirisameWidth = 613;
    private const double KirisameHeight = 113;
    private static readonly DrawingImage KirisameArtwork = DrawKirisame();

    private static FrameworkElement KirisameTitle(double w)
    {
        var title = new Image
        {
            Width = w,
            Height = w * KirisameHeight / KirisameWidth,
            Source = KirisameArtwork,
            IsHitTestVisible = false
        };
        AutomationProperties.SetName(title, "KIRISAME");
        return title;
    }

    private static DrawingImage DrawKirisame()
    {
        var ink = new SolidColorBrush(Color.FromRgb(0xF6, 0xF4, 0xEF));
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, KirisameWidth, KirisameHeight));
            void Letter(double left, string outline)
            {
                context.PushTransform(new TranslateTransform(left, 0));
                context.DrawGeometry(ink, null, ShapeOf(outline));
                context.Pop();
            }

            // K
            Letter(0,
                "M0 2 H41 V4 Q31 6 31 12 V48 L62 12 Q67 6 54 4 V2 H88 V4 Q77 6 70 14 L46 40 L75 90 " +
                "Q80 99 88 100 V102 H72 C62 102 56 99 51 90 L31 54 V92 Q31 98 41 100 V102 H0 V100 " +
                "Q10 98 10 92 V12 Q10 6 0 4 Z");

            // I
            Letter(92,
                "M0 2 H41 V4 Q31 6 31 12 V92 Q31 98 41 100 V102 H0 V100 Q10 98 10 92 V12 Q10 6 0 4 Z");

            // R
            Letter(137,
                "M0 2 H40 C61 2 74 9 74 26 C74 39 65 48 51 52 C69 59 71 104 111 111 V113 " +
                "C74 113 63 104 54 88 L38 59 Q36 55 31 55 V92 Q31 98 41 100 V102 H0 V100 Q10 98 10 92 " +
                "V12 Q10 6 0 4 Z M31 7 V50 H36 C48 50 53 43 53 28 C53 13 48 7 36 7 Z");

            // I with a shortened foot to clear the tail of R
            Letter(223,
                "M0 2 H41 V4 Q31 6 31 12 V92 Q31 98 41 100 V102 H7 Q10 100 10 92 V12 Q10 6 0 4 Z");

            // S
            Letter(271,
                "M55 0 L54 29 H52 C49 14 42 5 29 5 C19 5 13 11 13 20 C13 29 21 34 35 42 " +
                "C54 53 62 61 62 76 C62 93 49 104 31 104 C20 104 13 101 7 97 L3 103 H1 L1 70 H3 " +
                "C7 86 15 99 31 99 C43 99 49 93 49 84 C49 75 43 70 27 61 C11 52 3 43 3 29 " +
                "C3 12 16 0 31 0 C41 0 47 4 50 6 Z");

            // A
            Letter(333,
                "M0 102 V100 Q7 98 10 89 L41 0 H45 L78 92 Q80 98 88 100 V102 H46 V100 Q58 98 55 90 " +
                "L49 71 L22 74 L16 90 Q13 98 27 100 V102 Z M24 68 L47 65 L35.5 31 Z");

            // M
            Letter(425,
                "M0 2 H31 L57 71 L82 2 H111 V4 Q101 6 101 12 V92 Q101 98 111 100 V102 H70 V100 " +
                "Q80 98 80 92 V24 L50 103 H47 L16 24 V92 Q16 98 27 100 V102 H0 V100 Q10 98 10 92 V12 " +
                "Q10 6 0 4 Z");

            // E
            Letter(540,
                "M0 2 H65 L64 29 H62 Q59 7 42 7 H31 V48 H40 Q52 48 55 32 H57 V70 H55 Q52 53 40 53 H31 " +
                "V97 H40 Q59 97 71 73 H73 L66 102 H0 V100 Q10 98 10 92 V12 Q10 6 0 4 Z");
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
