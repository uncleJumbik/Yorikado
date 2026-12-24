using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Yorikado;

partial class Shell : Window
{
    // Geometry is immutable and shared. Each control owns its own lightweight drawing.
    private const string HeartOutline =
        "M12 21 L3.8 12.7 C-1.6 7.1 6.4 -0.5 12 5.7 C17.6 -0.5 25.6 7.1 20.2 12.7 Z";
    private const string CircleOutline = "M12 2 A10 10 0 1 1 12 22 A10 10 0 1 1 12 2 Z ";

    private static readonly IReadOnlyDictionary<string, Geometry> Glyphs = new Dictionary<string, Geometry>
    {
        ["monitor"] = ShapeOf("M4 3.5 H20 Q22 3.5 22 5.5 V15 Q22 17 20 17 H4 Q2 17 2 15 V5.5 Q2 3.5 4 3.5 Z M12 17 V21 M8 21 H16"),
        ["mouse"] = ShapeOf("M5 9 A7 7 0 0 1 19 9 V15 A7 7 0 0 1 5 15 Z M12 6 V10"),
        ["volume"] = ShapeOf("M2 9 H6 L11 4 V20 L6 15 H2 Z M15.5 8 A5.6 5.6 0 0 1 15.5 16 M18.5 5 A9.65 9.65 0 0 1 18.5 19"),
        ["mute"] = ShapeOf("M2 9 H6 L11 4 V20 L6 15 H2 Z M16 9 L22 15 M22 9 L16 15"),
        ["keyboard"] = ShapeOf("M4 5 H20 Q22 5 22 7 V17 Q22 19 20 19 H4 Q2 19 2 17 V7 Q2 5 4 5 Z M6 9 h.1 M10 9 h.1 M14 9 h.1 M18 9 h.1 M6 12 h.1 M10 12 h.1 M14 12 h.1 M18 12 h.1 M8 15 H16"),
        ["palette"] = ShapeOf("M12 2 C6.4 2 2 6.4 2 12 C2 18 7 22 12.2 22 C17 22 11.1 15 16 15 H18 C20.6 15 22 13.6 22 11.4 C22 5.7 16.9 2 12 2 Z M6.2 12 h.25 M8.7 7.6 h.25 M13.5 6.6 h.25 M17.6 9.7 h.25"),
        ["reset"] = ShapeOf("M3 4 V10 H9 M3.3 9.1 A9.1 9.1 0 1 1 3.7 16"),
        ["down"] = ShapeOf("M6 9 L12 15 L18 9"),
        ["check"] = ShapeOf("M4 12 L9 17 L20 6"),
        ["clock"] = ShapeOf(CircleOutline + "M12 6 V12 L16.5 14.5"),
        ["headset"] = ShapeOf("M3 15 V11 A9 9 0 0 1 21 11 V16 Q21 21.5 15.5 21.5 H12 M3 11 H6 Q8 11 8 13 V16 Q8 18 6 18 H5 Q3 18 3 16 Z M21 11 H18 Q16 11 16 13 V16 Q16 18 18 18 H20.5"),
        ["gear"] = ShapeOf("M10.4 2 H13.6 L14.2 4.4 15.9 5.1 18 3.8 20.2 6 18.9 8.1 19.6 9.8 22 10.4 V13.6 L19.6 14.2 18.9 15.9 20.2 18 18 20.2 15.9 18.9 14.2 19.6 13.6 22 H10.4 L9.8 19.6 8.1 18.9 6 20.2 3.8 18 5.1 15.9 4.4 14.2 2 13.6 V10.4 L4.4 9.8 5.1 8.1 3.8 6 6 3.8 8.1 5.1 9.8 4.4 Z M12 8.5 A3.5 3.5 0 1 1 12 15.5 A3.5 3.5 0 1 1 12 8.5 Z"),
        ["exit"] = ShapeOf("M11 3 H5 Q3 3 3 5 V19 Q3 21 5 21 H11 M10 12 H22 M17 7 L22 12 L17 17"),
        ["search"] = ShapeOf("M10.5 2.5 A8 8 0 1 1 10.5 18.5 A8 8 0 1 1 10.5 2.5 Z M16.3 16.3 L21.5 21.5"),
        ["phone"] = ShapeOf("M3 4 L6 2.5 Q7.3 1.8 8 3.1 L10 7.2 Q10.6 8.2 9.9 9 L8.3 10.7 Q10.2 14 13.4 15.7 L15 14 Q15.8 13.2 17 14 L21 16 Q22.2 16.7 21.5 18 L20 21 Q19.3 22 17.8 21.7 C9.5 20 4 14.5 2.3 6.2 Q2 4.8 3 4 Z"),
        ["lock"] = ShapeOf("M6 10 H18 Q20 10 20 12 V19 Q20 21 18 21 H6 Q4 21 4 19 V12 Q4 10 6 10 Z M7 10 V7 A5 5 0 0 1 17 7 V10 M12 14.5 V16.8"),
        ["eye"] = ShapeOf("M1.8 12 Q6 5 12 5 Q18 5 22.2 12 Q18 19 12 19 Q6 19 1.8 12 Z M12 9 A3 3 0 1 1 12 15 A3 3 0 1 1 12 9 Z"),
        ["eyeoff"] = ShapeOf("M3 3 L21 21 M10 5.2 Q17.5 4.2 22.2 12 Q21 14 19 15.8 M15.2 18.5 Q7.6 20.6 1.8 12 Q3.8 8.8 6.5 7 M10 10 A3 3 0 0 0 14 14"),
        ["heart"] = ShapeOf(HeartOutline),
        ["filledheart"] = ShapeOf(HeartOutline),
        ["play"] = ShapeOf("M5 4 Q5 1.6 7 2.8 L21 10.9 Q22.7 12 21 13.1 L7 21.2 Q5 22.4 5 20 Z"),
        ["arrow"] = ShapeOf("M3 12 H21 M14 5 L21 12 L14 19"),
        ["sort"] = ShapeOf("M7 21 V3 M3 7 L7 3 L11 7 M17 3 V21 M13 17 L17 21 L21 17"),
        ["edit"] = ShapeOf("M3 21 L4 15.3 L16.7 2.6 Q17.8 1.5 19 2.7 L21.3 5 Q22.5 6.2 21.4 7.3 L8.7 20 Z M14.5 4.8 L19.2 9.5"),
        ["camera"] = ShapeOf("M4 6 H7 L9 3 H15 L17 6 H20 Q22 6 22 8 V18 Q22 20 20 20 H4 Q2 20 2 18 V8 Q2 6 4 6 Z M12 9 A4 4 0 1 1 12 17 A4 4 0 1 1 12 9 Z"),
        ["calendar"] = ShapeOf("M5 4 H19 Q21 4 21 6 V19 Q21 21 19 21 H5 Q3 21 3 19 V6 Q3 4 5 4 Z M7.5 2 V6 M16.5 2 V6 M3 10 H21 M7.5 14 h.1 M12 14 h.1 M16.5 14 h.1 M7.5 17.5 h.1 M12 17.5 h.1"),
        ["cart"] = ShapeOf("M1.7 3 H4 Q5 3 5.2 4 L7.2 15 Q7.5 16.5 9 16.5 H18 Q19.5 16.5 20 15 L22 7 H6 M9 19 A1.1 1.1 0 1 1 9 21.2 A1.1 1.1 0 1 1 9 19 Z M18 19 A1.1 1.1 0 1 1 18 21.2 A1.1 1.1 0 1 1 18 19 Z"),
        ["plus"] = ShapeOf("M4 12 H20 M12 4 V20"),
        ["minus"] = ShapeOf("M4 12 H20"),
        ["close"] = ShapeOf("M5 5 L19 19 M19 5 L5 19"),
        ["wallet"] = ShapeOf("M21 10 V8 Q21 6 19 6 H4.5 A1.75 1.75 0 0 1 4.5 2.5 H17 Q19 2.5 19 4.5 V6 M2.75 4.25 V18 Q2.75 20.5 5 20.5 H19 Q21 20.5 21 18.5 V16 M22 10.5 H16.5 A2.75 2.75 0 0 0 16.5 16 H22 Z M17 13.25 h.1"),
        ["user"] = ShapeOf("M12 2.5 A4.5 4.5 0 1 1 12 11.5 A4.5 4.5 0 1 1 12 2.5 Z M3.5 21 Q4.5 15 12 15 Q19.5 15 20.5 21"),
        ["key"] = ShapeOf("M9.5 9 A6.5 6.5 0 1 0 15 14.5 L22 7.5 V2 H16.5 Z M17.5 6.5 L20 9 M14.4 9.6 L16.9 12.1 M7 17 h.2"),
        ["globe"] = ShapeOf(CircleOutline + "M2 12 H22 M12 2 C6.5 7 6.5 17 12 22 C17.5 17 17.5 7 12 2 Z"),
        ["apps"] = ShapeOf("M3 3 H10 V10 H3 Z M14 3 H21 V10 H14 Z M3 14 H10 V21 H3 Z M14 14 H21 V21 H14 Z"),
        ["gamepad"] = ShapeOf("M7 6 H17 Q20 6 21 10 L22.2 16 Q22.8 19.2 20 19 Q18.7 19 16 15.5 H8 Q5.3 19 4 19 Q1.2 19.2 1.8 16 L3 10 Q4 6 7 6 Z M5.5 10.8 H9.5 M7.5 8.8 V12.8 M15.1 11.7 h.2 M17.8 9.4 h.2"),
        ["back"] = ShapeOf("M21 12 H3 M10 5 L3 12 L10 19"),
        ["maximize"] = ShapeOf("M3 9 V3 H9 M15 3 H21 V9 M21 15 V21 H15 M9 21 H3 V15"),
        ["minimize"] = ShapeOf("M9 3 V9 H3 M21 9 H15 V3 M15 21 V15 H21 M3 15 H9 V21"),
        ["power"] = ShapeOf("M12 2 V12 M6.5 5.5 A9 9 0 1 0 17.5 5.5"),
        ["chevron"] = ShapeOf("M9 5 L16 12 L9 19"),
        ["bookmark"] = ShapeOf("M5 21 V4 Q5 2 7 2 H17 Q19 2 19 4 V21 L12 16 Z"),
        ["checkcircle"] = ShapeOf(CircleOutline + "M7.5 12 L10.7 15.2 L16.7 9"),
        ["trash"] = ShapeOf("M3 6 H21 M5 6 L6 20 Q6 21 8 21 H16 Q18 21 18 20 L19 6 M8 6 L9 3 H15 L16 6 M10 10 V17 M14 10 V17"),
        ["help"] = ShapeOf(CircleOutline + "M8.8 9 A3.25 3.1 0 1 1 13.7 11.5 Q12 12.6 12 14 M12 17.4 h.1"),
        ["copy"] = ShapeOf("M8 10 Q8 8 10 8 H19 Q21 8 21 10 V19 Q21 21 19 21 H10 Q8 21 8 19 Z M4.5 16 Q2.5 16 2.5 14 V4.5 Q2.5 2.5 4.5 2.5 H14 Q16 2.5 16 4.5"),
        ["discord"] = ShapeOf("M6.5 4 H17.5 Q22 4 22 8.5 V14 Q22 18.5 17.5 18.5 H15 L12 21.5 L9 18.5 H6.5 Q2 18.5 2 14 V8.5 Q2 4 6.5 4 Z M8.4 9 V11 M15.6 9 V11 M8.5 14 Q12 16 15.5 14"),
        ["steam"] = ShapeOf("M16.5 3 A4.5 4.5 0 1 1 16.5 12 A4.5 4.5 0 1 1 16.5 3 Z M7 14 A3.5 3.5 0 1 1 7 21 A3.5 3.5 0 1 1 7 14 Z M12 7.5 L6.5 14 M10.5 17.5 L16.5 12 M16.4 7.5 h.2"),
        ["telegram"] = ShapeOf("M2 11 L22 3 L18.2 21 L11 15 L8 18.7 V13 Z M8 13 L16.6 8.5 L11 15"),
        ["chrome"] = ShapeOf(CircleOutline + "M12 8 A4 4 0 1 1 12 16 A4 4 0 1 1 12 8 Z M12 8 H21 M15.4 14 L11 22 M8.6 14 L4 6")
    };

    private static Geometry ShapeOf(string data)
    {
        var shape = Geometry.Parse(data);
        shape.Freeze();
        return shape;
    }

    private static DrawingGroup IconFrame(double units)
    {
        var drawing = new DrawingGroup();
        // Keep identical optical margins for small and large symbols.
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null,
            new RectangleGeometry(new Rect(0, 0, units, units))));
        return drawing;
    }

    private static Image RenderIcon(DrawingGroup drawing, double size)
    {
        var image = new DrawingImage(drawing);
        if (image.CanFreeze) image.Freeze();
        return new Image { Width = size, Height = size, Source = image, IsHitTestVisible = false };
    }

    private new FrameworkElement Icon(string id, double size = 30, string color = White)
    {
        if (!Glyphs.TryGetValue(id, out var glyph)) glyph = Glyphs["help"];
        var drawing = IconFrame(24);
        var brush = B(color);
        // Use a lighter relative stroke on large controls, especially the clock.
        var pen = new Pen(brush, size switch { >= 40 => 1.4, >= 28 => 1.6, _ => 1.8 })
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        bool solid = id is "play" or "filledheart";
        drawing.Children.Add(new GeometryDrawing(solid ? brush : null, id == "play" ? null : pen, glyph));
        return RenderIcon(drawing, size);
    }

    private static readonly Geometry Kitsune = ShapeOf(
        "M3 2 Q17 7 24 16 L32 12 L40 16 Q47 7 61 2 Q63 14 55 30 Q57 35 62 39 Q55 40 48 36 Q51 42 56 46 Q46 46 38 57 Q32 66 26 57 Q18 46 8 46 Q13 42 16 36 Q9 40 2 39 Q7 35 9 30 Q1 14 3 2 Z" +
        " M10 13 Q11 22 17 26 Q20 20 24 20 Q16 19 10 13 Z" +
        " M54 13 Q53 22 47 26 Q44 20 40 20 Q48 19 54 13 Z" +
        " M12 27 Q20 31 29 36 L28 43 Q17 40 12 27 Z" +
        " M52 27 Q44 31 35 36 L36 43 Q47 40 52 27 Z" +
        " M27 50 Q32 48 37 50 Q32 58 27 50 Z" +
        " M32 18 L36 24 L32 34 L28 24 Z");

    private FrameworkElement Mark(double size = 46)
    {
        var mark = IconFrame(64);
        mark.Children.Add(new GeometryDrawing(B("#FF714D"), null, Kitsune));
        return RenderIcon(mark, size);
    }
}
