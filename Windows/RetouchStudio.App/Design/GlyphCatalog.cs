using System.Windows;
using System.Windows.Media;

namespace RetouchStudio.App.Design;

/// <summary>
/// The two paths a glyph is made of: the stroked line work and, for the marks that
/// carry solid ink, the filled parts.
/// </summary>
/// <param name="Stroke">Drawn with the round-capped pen.</param>
/// <param name="Fill">Drawn as solid ink under the stroke.</param>
public readonly record struct GlyphArt(Geometry Stroke, Geometry? Fill);

/// <summary>
/// Builds one glyph on the 24-unit grid.
///
/// This mirrors the private <c>Pen</c> struct in <c>LineIcon.swift</c> method for
/// method, because the glyph definitions below are transcriptions of that file: the
/// same fluent calls, the same numbers, the same quad-to-cubic behaviour. Keeping the
/// shape of the DSL is what lets a reviewer compare a Windows glyph against the macOS
/// one line by line.
///
/// WPF draws y-down like the Core Graphics canvas the reference draws into, so angles
/// and rotations carry across unchanged.
/// </summary>
internal sealed class GlyphPen
{
    private readonly double _u;
    private readonly PathGeometry _path = new();
    private PathFigure? _figure;

    /// <summary>
    /// The current point, tracked here rather than read back off the last segment:
    /// WPF's <c>PathSegment</c> base class has no end point, and a quad needs one to
    /// convert itself into a cubic.
    /// </summary>
    private Point _current;

    internal GlyphPen(double unit) => _u = unit;

    /// <summary>The finished geometry. Empty paths are legal and draw nothing.</summary>
    internal Geometry Finish() => _path;

    private Point P(double x, double y) => new(x * _u, y * _u);

    private Rect R(double x, double y, double w, double h) =>
        new(x * _u, y * _u, w * _u, h * _u);

    private GlyphPen RequireFigure()
    {
        if (_figure is null)
        {
            throw new InvalidOperationException("A glyph path must move before it draws.");
        }

        return this;
    }

    internal GlyphPen Move(double x, double y)
    {
        _current = P(x, y);
        _figure = new PathFigure { StartPoint = _current, IsClosed = false };
        _path.Figures.Add(_figure);
        return this;
    }

    internal GlyphPen Line(double x, double y)
    {
        RequireFigure();
        _current = P(x, y);
        _figure!.Segments.Add(new LineSegment(_current, true));
        return this;
    }

    /// <summary>
    /// A quadratic curve, expressed as the cubic WPF actually stores. The control point
    /// is placed at two thirds of the way from each end, which is the exact conversion,
    /// so a glyph reads the same curve SwiftUI draws.
    /// </summary>
    internal GlyphPen Quad(double cx, double cy, double x, double y)
    {
        RequireFigure();
        var start = _current;
        var end = P(x, y);
        var control = P(cx, cy);
        var c1 = new Point(start.X + (control.X - start.X) * 2 / 3,
                           start.Y + (control.Y - start.Y) * 2 / 3);
        var c2 = new Point(end.X + (control.X - end.X) * 2 / 3,
                           end.Y + (control.Y - end.Y) * 2 / 3);
        _figure!.Segments.Add(new BezierSegment(c1, c2, end, true));
        _current = end;
        return this;
    }

    internal GlyphPen Curve(double c1x, double c1y, double c2x, double c2y, double x, double y)
    {
        RequireFigure();
        _current = P(x, y);
        _figure!.Segments.Add(new BezierSegment(P(c1x, c1y), P(c2x, c2y), _current, true));
        return this;
    }

    internal GlyphPen Close()
    {
        RequireFigure();
        _figure!.IsClosed = true;
        // Closing ends the subpath; the next move starts a fresh figure.
        _current = _figure.StartPoint;
        _figure = null;
        return this;
    }

    /// <summary>
    /// A full ellipse as two arcs, so an oval stays inside the same path the way
    /// <c>addEllipse</c> keeps it inside a Core Graphics path. Closed, so the filled
    /// parts of a glyph render as discs rather than outlines.
    /// </summary>
    internal GlyphPen Oval(double x, double y, double w, double h)
    {
        var rect = R(x, y, w, h);
        var rx = rect.Width / 2;
        var ry = rect.Height / 2;
        var left = new Point(rect.Left, rect.Top + ry);
        var right = new Point(rect.Right, rect.Top + ry);
        var figure = new PathFigure { StartPoint = left, IsClosed = true };
        figure.Segments.Add(new ArcSegment(right, new Size(rx, ry), 0, false,
            SweepDirection.Clockwise, true));
        figure.Segments.Add(new ArcSegment(left, new Size(rx, ry), 0, false,
            SweepDirection.Clockwise, true));
        _path.Figures.Add(figure);
        _figure = null;
        return this;
    }

    internal GlyphPen RoundRect(double x, double y, double w, double h, double corner)
    {
        var rect = R(x, y, w, h);
        var radius = Math.Min(corner * _u, Math.Min(rect.Width, rect.Height) / 2);
        var left = new Point(rect.Left + radius, rect.Top);
        var figure = new PathFigure { StartPoint = left, IsClosed = true };
        var size = new Size(radius, radius);
        figure.Segments.Add(new LineSegment(new Point(rect.Right - radius, rect.Top), true));
        figure.Segments.Add(new ArcSegment(new Point(rect.Right, rect.Top + radius), size, 0,
            false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(new Point(rect.Right, rect.Bottom - radius), true));
        figure.Segments.Add(new ArcSegment(new Point(rect.Right - radius, rect.Bottom), size, 0,
            false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(new Point(rect.Left + radius, rect.Bottom), true));
        figure.Segments.Add(new ArcSegment(new Point(rect.Left, rect.Bottom - radius), size, 0,
            false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(new Point(rect.Left, rect.Top + radius), true));
        figure.Segments.Add(new ArcSegment(left, size, 0, false, SweepDirection.Clockwise, true));
        _path.Figures.Add(figure);
        _figure = null;
        return this;
    }

    /// <summary>
    /// An arc from one angle to another, sweeping the way the reference does: it walks
    /// the angle upward, which in a y-down canvas is the direction that reads as
    /// clockwise. Angles are degrees, centre and radius are grid units.
    /// </summary>
    internal GlyphPen Arc(double cx, double cy, double radius, double from, double to)
    {
        var centre = P(cx, cy);
        var r = radius * _u;
        var start = PointOn(centre, r, from);
        var end = PointOn(centre, r, to);
        var sweep = to - from;
        if (Math.Abs(sweep) < 1e-6)
        {
            return this;
        }

        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0,
            Math.Abs(sweep) > 180, sweep >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
            true));
        _path.Figures.Add(figure);
        _figure = figure;
        _current = end;
        return this;
    }

    private static Point PointOn(Point centre, double r, double degrees)
    {
        var radians = degrees * Math.PI / 180.0;
        return new Point(centre.X + r * Math.Cos(radians), centre.Y + r * Math.Sin(radians));
    }

    /// <summary>A filled disc, which is an oval with no gap around it.</summary>
    internal GlyphPen Dot(double x, double y, double radius = 1) =>
        Oval(x - radius, y - radius, radius * 2, radius * 2);

    /// <summary>
    /// The four-point sparkle the whole app uses for "make this better": straight out to
    /// a point, then curved back through <c>radius * 0.18</c>.
    /// </summary>
    internal GlyphPen Star(double cx, double cy, double radius)
    {
        var inset = radius * 0.18;
        return Move(cx, cy - radius)
            .Quad(cx + inset, cy - inset, cx + radius, cy)
            .Quad(cx + inset, cy + inset, cx, cy + radius)
            .Quad(cx - inset, cy + inset, cx - radius, cy)
            .Quad(cx - inset, cy - inset, cx, cy - radius)
            .Close();
    }

    /// <summary>
    /// A five-point star, used only where the reference falls back to a system symbol
    /// that draws one. Point radius and a 0.42 inner radius give the same visual weight
    /// as the sparkle at the same size.
    /// </summary>
    internal GlyphPen Star5(double cx, double cy, double radius)
    {
        var inner = radius * 0.42;
        for (var i = 0; i < 10; i++)
        {
            var angle = -90 + i * 36.0;
            var r = i % 2 == 0 ? radius : inner;
            var point = PointOn(new Point(cx, cy), r, angle);
            if (i == 0)
            {
                Move(point.X / _u, point.Y / _u);
            }
            else
            {
                Line(point.X / _u, point.Y / _u);
            }
        }

        return Close();
    }

    /// <summary>
    /// Turn the whole glyph about the centre of the grid. The reference draws the
    /// bandage upright and rotates it, which is easier to read than slanted numbers.
    /// </summary>
    internal GlyphPen Rotated(double degrees)
    {
        _path.Transform = new RotateTransform(degrees, 12 * _u, 12 * _u);
        return this;
    }
}

/// <summary>
/// The Windows copy of <c>LineIcon.swift</c>: every glyph the reference draws, ported
/// number for number, plus the marks the reference left to the system symbol set and
/// that a Windows build has to draw itself.
///
/// The stroke rule is the reference's, including why it exists:
/// <c>min(2.2, max(0.9, size * (emphasised ? 0.095 : 0.075)))</c> keeps one line weight
/// across the whole set at any size, so a 19-point tool mark and a 14-point bullet read
/// as one family. Round caps and round joins, no text characters anywhere.
/// </summary>
public static class GlyphCatalog
{
    private delegate void Draw(GlyphPen pen);

    private readonly record struct Glyph(Draw Stroke, Draw? Fill);

    /// <summary>Stroke weight rule, kept where the geometry rule lives.</summary>
    public static double StrokeWeight(double size, bool emphasised) =>
        Math.Min(2.2, Math.Max(0.9, size * (emphasised ? 0.095 : 0.075)));

    private static readonly Dictionary<string, Glyph> Glyphs = new(StringComparer.Ordinal)
    {
        // MARK: Tools

        ["sparkles"] = new(g => g.Star(9.5, 10, 6.5).Star(17.6, 17, 3.4), null),

        ["bandage"] = new(g => g
            .RoundRect(4, 8.6, 16, 6.8, 3.4)
            .Rotated(-45),
            g => g.Dot(10.4, 10.4).Dot(13.6, 13.6).Dot(13.6, 10.4).Dot(10.4, 13.6)),

        // The reshape tool: a face with the cheeks pulled outward.
        ["face.smiling"] = new(g => g
            .Oval(5.4, 5.4, 13.2, 13.2)
            .Move(9.2, 13.6).Quad(12, 16.2, 14.8, 13.6)
            .Move(1.2, 12).Line(4.2, 12)
            .Move(2.8, 10.4).Line(1.2, 12).Line(2.8, 13.6)
            .Move(22.8, 12).Line(19.8, 12)
            .Move(21.2, 10.4).Line(22.8, 12).Line(21.2, 13.6),
            g => g.Dot(9.6, 10.6, 0.8).Dot(14.4, 10.6, 0.8)),

        ["eye"] = new(g => g
            .Move(2, 12).Quad(12, 3.6, 22, 12).Quad(12, 20.4, 2, 12).Close()
            .Oval(9, 9, 6, 6),
            g => g.Dot(12, 12, 1.5)),

        ["paintpalette"] = new(g => g
            .Oval(2.6, 4.4, 18.8, 15.2)
            .Oval(5.6, 13.4, 4, 4),
            g => g.Dot(8, 9, 1.15).Dot(12.6, 7.4, 1.15).Dot(16.8, 9.6, 1.15).Dot(16.4, 14.2, 1.15)),

        ["camera.filters"] = new(g => g.Oval(3.5, 3.5, 17, 17),
            g => g.Move(12, 3.5).Arc(12, 12, 8.5, -90, 90).Close()),

        ["film"] = new(g => g
            .RoundRect(2.6, 5.4, 18.8, 13.2, 2.2)
            .Move(6.4, 5.4).Line(6.4, 18.6)
            .Move(17.6, 5.4).Line(17.6, 18.6),
            g => g.Dot(4.5, 8.2, 0.85).Dot(4.5, 12, 0.85).Dot(4.5, 15.8, 0.85)
                  .Dot(19.5, 8.2, 0.85).Dot(19.5, 12, 0.85).Dot(19.5, 15.8, 0.85)),

        ["crop"] = new(g => g
            .Move(6.6, 2.4).Line(6.6, 17.4).Line(21.6, 17.4)
            .Move(2.4, 6.6).Line(17.4, 6.6).Line(17.4, 21.6), null),

        // MARK: Generative actions

        ["wand.and.stars"] = new(g => g
            .Move(3, 21).Line(13.6, 10.4)
            .Star(17.4, 6.8, 3.9).Star(8.4, 5.4, 2.3),
            g => g.Dot(21.4, 12.6, 0.95)),

        ["wand.and.rays"] = new(g => g
            .Move(3.4, 20.6).Line(13.8, 10.2)
            .Move(15.6, 12).Line(19.4, 15.8)
            .Move(17.4, 8.6).Line(21.6, 9.4)
            .Move(12, 6.6).Line(12.8, 2.4),
            g => g.Dot(20.8, 13.4, 0.95).Dot(9.4, 4.4, 0.95)),

        ["mouth"] = new(g => g
            .Move(3, 12.4)
            .Quad(6.4, 8.6, 9.4, 10.6).Quad(10.7, 11.4, 12, 10.6)
            .Quad(14.6, 8.6, 21, 12.4)
            .Quad(16.6, 17.8, 12, 17.8).Quad(7.4, 17.8, 3, 12.4).Close()
            .Move(3, 12.4).Line(21, 12.4), null),

        // The pan hint: a body with an arrow on every side.
        ["hand.draw"] = new(g => g
            .Move(12, 3.4).Line(12, 20.6)
            .Move(8.6, 6.8).Line(12, 3.4).Line(15.4, 6.8)
            .Move(8.6, 17.2).Line(12, 20.6).Line(15.4, 17.2)
            .Move(3.4, 12).Line(20.6, 12)
            .Move(6.8, 8.6).Line(3.4, 12).Line(6.8, 15.4)
            .Move(17.2, 8.6).Line(20.6, 12).Line(17.2, 15.4), null),

        // MARK: Revert, history and export

        ["arrow.uturn.backward"] = new(g => g
            .Move(8, 5).Line(3.4, 9.6).Line(8, 14.2)
            .Move(3.4, 9.6).Line(14.4, 9.6)
            .Curve(19.4, 9.6, 19.4, 18.8, 14.4, 18.8).Line(7.6, 18.8), null),

        ["arrow.uturn.forward"] = new(g => g
            .Move(16, 5).Line(20.6, 9.6).Line(16, 14.2)
            .Move(20.6, 9.6).Line(9.6, 9.6)
            .Curve(4.6, 9.6, 4.6, 18.8, 9.6, 18.8).Line(16.4, 18.8), null),

        // A ring that opens at the top-left, so it reads as "start over".
        ["arrow.counterclockwise"] = new(g => g
            .Arc(12, 12, 8, -85, 210)
            .Move(12.6, 2.4).Line(9, 4.4).Line(12.6, 6.4), null),

        ["arrow.down.to.line.compact"] = new(g => g
            .Move(12, 3.4).Line(12, 14)
            .Move(7.6, 9.6).Line(12, 14).Line(16.4, 9.6)
            .Move(4, 17).Line(4, 20.6).Line(20, 20.6).Line(20, 17), null),

        // MARK: Canvas controls

        ["arrow.up.left.and.arrow.down.right"] = new(g => g
            .Move(3, 8.6).Line(3, 3).Line(8.6, 3)
            .Move(15.4, 3).Line(21, 3).Line(21, 8.6)
            .Move(21, 15.4).Line(21, 21).Line(15.4, 21)
            .Move(8.6, 21).Line(3, 21).Line(3, 15.4), null),

        ["minus.magnifyingglass"] = new(g => g
            .Oval(4, 4, 13, 13).Move(15.4, 15.4).Line(21, 21)
            .Move(7.6, 10.5).Line(13.4, 10.5), null),

        ["plus.magnifyingglass"] = new(g => g
            .Oval(4, 4, 13, 13).Move(15.4, 15.4).Line(21, 21)
            .Move(7.6, 10.5).Line(13.4, 10.5)
            .Move(10.5, 7.6).Line(10.5, 13.4), null),

        ["rectangle.split.2x1"] = new(g => g
            .RoundRect(3, 5, 18, 14, 2.2).Move(12, 5).Line(12, 19), null),

        ["face.dashed"] = new(g => g
            .RoundRect(3.4, 3.4, 17.2, 17.2, 4.4)
            .Move(8.4, 14.4).Quad(12, 17.6, 15.6, 14.4),
            g => g.Dot(9.4, 10.4, 1.05).Dot(14.6, 10.4, 1.05)),

        ["arrow.left.and.right"] = new(g => g
            .Move(3, 12).Line(21, 12)
            .Move(7, 8).Line(3, 12).Line(7, 16)
            .Move(17, 8).Line(21, 12).Line(17, 16), null),

        // MARK: Small state marks

        ["chevron.down"] = new(g => g.Move(7, 10).Line(12, 15).Line(17, 10), null),

        ["xmark.circle"] = new(g => g
            .Oval(3.5, 3.5, 17, 17)
            .Move(9.2, 9.2).Line(14.8, 14.8)
            .Move(14.8, 9.2).Line(9.2, 14.8), null),

        ["checkmark.circle.fill"] = new(g => g
            .Oval(3.5, 3.5, 17, 17)
            .Move(7.6, 12.4).Line(10.6, 15.4).Line(16.4, 8.8), null),

        ["exclamationmark.triangle.fill"] = new(g => g
            .Move(12, 3.6).Line(21.2, 19.8).Line(2.8, 19.8).Close()
            .Move(12, 9.6).Line(12, 14.4),
            g => g.Dot(12, 17.2, 0.95)),

        ["photo"] = new(g => g
            .RoundRect(3, 5, 18, 14, 2.4)
            .Move(6, 16.4).Line(10, 11.6).Line(13, 14.6)
            .Line(16, 11.4).Line(19, 15.4),
            g => g.Dot(8, 8.6, 1.3)),

        ["photo.on.rectangle.angled"] = new(g => g
            .Move(6.6, 4.8).Line(18.2, 4.8).Quad(20.6, 4.8, 20.6, 7.2)
            .Line(20.6, 13.8)
            .RoundRect(3, 7.6, 14.6, 12.8, 2.4)
            .Move(5.8, 17.2).Line(8.8, 13.6).Line(11.2, 15.8)
            .Line(13.8, 12.8).Line(16.2, 15.6),
            g => g.Dot(7, 11, 1.1)),

        // MARK: Marks the reference takes from the system symbol set
        //
        // These four tool marks and the help mark have no drawing in LineIcon.swift:
        // the macOS app renders them as SF Symbols. Windows has no equivalent set, and
        // the rule for this shell is no text characters standing in for icons, so they
        // are drawn here on the same grid with the same pen. Each keeps the metaphor the
        // symbol name describes.

        // Body: the silhouette SF Symbols draws for this name - a solid head, a solid torso
        // block and two solid legs, no ground line and no stick arms (the reference's own
        // rendering, 4x crop in fse-p2-crops/ref-pills-9-11.png). The host drawing replaces
        // the system symbol, so the fill carries the whole shape and the stroke stays empty.
        ["figure.stand"] = new(_ => { },
            g => g
                .Oval(10.2, 2.8, 3.6, 3.6)
                .RoundRect(8.7, 7.0, 6.6, 7.6, 2.6)
                .RoundRect(9.4, 14.4, 2.2, 7.0, 1.1)
                .RoundRect(12.4, 14.4, 2.2, 7.0, 1.1)),

        // Background: a person in front of a dot grid, the reference's own reading of the
        // symbol (ref-pills-9-11.png): dots across the whole square, a solid head and a solid
        // bell-shaped torso over them. One fill brush means the dots inside the silhouette
        // simply union into it, which is what the reference shows.
        ["person.and.background.dotted"] = new(_ => { },
            g =>
            {
                for (var row = 0; row < 7; row++)
                {
                    for (var col = 0; col < 7; col++)
                    {
                        g.Dot(4.2 + col * 2.6, 4.2 + row * 2.6, 0.55);
                    }
                }
                g.Oval(9.5, 7.4, 5.0, 5.0);
                g.Move(7.9, 20.2).Line(7.9, 16.9).Quad(7.9, 13.4, 12, 13.4)
                    .Quad(16.1, 13.4, 16.1, 16.9).Line(16.1, 20.2).Close();
            }),

        // Stickers: a ring with a filled star at its centre (ref-pills-9-11.png). The ring is
        // the stroke; the star is the fill, so it reads solid the way the symbol does instead
        // of an outline.
        ["star.circle"] = new(g => g.Oval(3.5, 3.5, 17, 17),
            g => g.Star5(12, 12, 5.8)),

        // Analysis: four viewfinder corners around a centre mark.
        ["viewfinder"] = new(g => g
            .Move(3, 8.6).Line(3, 5.6).Quad(3, 3, 5.6, 3).Line(8.6, 3)
            .Move(15.4, 3).Line(18.4, 3).Quad(21, 3, 21, 5.6).Line(21, 8.6)
            .Move(21, 15.4).Line(21, 18.4).Quad(21, 21, 18.4, 21).Line(15.4, 21)
            .Move(8.6, 21).Line(5.6, 21).Quad(3, 21, 3, 18.4).Line(3, 15.4),
            g => g.Dot(12, 12, 1.6)),

        // Help: a question mark in a ring, for the bar's tour button.
        ["questionmark.circle"] = new(g => g
            .Oval(3.5, 3.5, 17, 17)
            .Move(9.6, 9.4).Quad(9.8, 6.6, 12, 6.6).Quad(14.5, 6.6, 14.5, 9.2)
            .Quad(14.5, 11.2, 12, 12.4).Line(12, 14.6),
            g => g.Dot(12, 17.6, 0.95)),

        // Local-only note: a shield with a keyhole, for the AI card.
        ["lock.shield"] = new(g => g
            .Move(12, 3.2).Line(19.6, 6).Line(19.6, 12.6)
            .Quad(19.6, 17.8, 12, 20.8).Quad(4.4, 17.8, 4.4, 12.6).Line(4.4, 6).Close()
            .Move(12, 11.6).Line(12, 14.6),
            g => g.Dot(12, 10.4, 1.25)),

        // Plain marks, used where the reference asks the system for a bare tick or cross.
        ["checkmark"] = new(g => g.Move(4.6, 12.6).Line(9.6, 17.6).Line(19.4, 6.6), null),

        ["xmark"] = new(g => g.Move(6, 6).Line(18, 18).Move(18, 6).Line(6, 18), null),

        ["magnifyingglass"] = new(g => g
            .Oval(4, 4, 13, 13).Move(15.4, 15.4).Line(21, 21), null),

        ["info.circle"] = new(g => g
            .Oval(3.5, 3.5, 17, 17).Move(12, 11).Line(12, 16.6),
            g => g.Dot(12, 8.4, 0.95)),
    };

    /// <summary>Every glyph key this registry can draw.</summary>
    public static IReadOnlyList<string> DrawnKeys =>
        Glyphs.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();

    public static bool Defines(string name) => Glyphs.ContainsKey(name);

    /// <summary>How many glyphs come straight from the macOS source.</summary>
    public static int CountPortedFromApple => 28;

    /// <summary>How many are this host's own drawing of a system-symbol name.</summary>
    public static int CountHostDrawn => Glyphs.Count - CountPortedFromApple;

    /// <summary>
    /// Build the artwork for a glyph at a given size. Returns null when the name is not
    /// in the registry, which the completeness checks treat as a defect rather than a
    /// reason to substitute a character.
    /// </summary>
    public static GlyphArt? Build(string name, double size)
    {
        if (!Glyphs.TryGetValue(name, out var glyph))
        {
            return null;
        }

        var unit = size / 24.0;
        var strokePen = new GlyphPen(unit);
        glyph.Stroke(strokePen);
        var stroke = strokePen.Finish();
        stroke.Freeze();

        Geometry? fill = null;
        if (glyph.Fill is { } fillDraw)
        {
            var fillPen = new GlyphPen(unit);
            fillDraw(fillPen);
            fill = fillPen.Finish();
            fill.Freeze();
        }

        return new GlyphArt(stroke, fill);
    }
}
