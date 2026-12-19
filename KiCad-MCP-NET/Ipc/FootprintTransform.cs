using Google.Protobuf;
using Any = Google.Protobuf.WellKnownTypes.Any;
using Kiapi.Board.Types;
using Kiapi.Common.Types;

namespace KiCad_MCP_NET.Ipc;

/// <summary>
/// Moves and rotates a footprint the way KiCad's own rotate/move does.
/// <para>
/// When KiCad applies an updated FootprintInstance, it sets the new position and angle and then rebuilds
/// every pad, graphic, text and field from the message, at the absolute coordinates the message holds.
/// So the client must transform all of those children itself; changing only the footprint's position
/// would leave them behind. Item types this class does not understand are refused rather than sent
/// back untransformed.
/// </para>
/// </summary>
public static class FootprintTransform
{
    private const string TypePrefix = "type.googleapis.com/";

    /// <summary>Items with no absolute geometry of their own: passed through unchanged.</summary>
    private static readonly HashSet<string> NoGeometry =
    [
        "kiapi.board.types.Group",
        "kiapi.board.types.Footprint3DModel", // offsets are footprint-relative
    ];

    public static void Apply(FootprintInstance fp, Vector2 newPosition, double newAngleDegrees)
    {
        var origin = fp.Position ?? new Vector2();
        var oldAngle = fp.Orientation?.ValueDegrees ?? 0;
        var delta = NormalizeDegrees(newAngleDegrees - oldAngle);
        var t = new Transform(origin, newPosition, delta);

        // Check everything first, so nothing is half-transformed when we refuse.
        var items = fp.Definition?.Items ?? [];
        foreach (var item in items)
        {
            var type = TypeName(item);
            // KiCad's API does not carry a text box's border line (width and style). Rebuilding the
            // footprint would reset it to the default, on any move, so refuse when a border is drawn.
            if (type == "kiapi.board.types.BoardTextBox" && item.Unpack<BoardTextBox>().Textbox?.BorderEnabled == true)
                throw new InvalidOperationException(
                    "This footprint has a text box with a border. KiCad's API does not pass on the border's line width and style, " +
                    "so moving it through the API would reset them. Move it in KiCad instead.");
            if (type == "kiapi.board.types.BoardTextBox" && !t.IsQuarterTurn)
                throw new InvalidOperationException("This footprint has a text box, which KiCad can only rotate in 90° steps.");
            if (type == "kiapi.board.types.BoardGraphicShape" && !t.IsQuarterTurn
                && item.Unpack<BoardGraphicShape>().Shape?.Rectangle is { CornerRadius.ValueNm: > 0 })
                throw new InvalidOperationException("This footprint has a rounded rectangle, which can only be rotated in 90° steps.");
            if (!Handlers.ContainsKey(type) && !NoGeometry.Contains(type))
                throw new InvalidOperationException(
                    $"This footprint contains a {type.Split('.').Last()}, which this server cannot move safely. Move it in KiCad instead.");
        }

        fp.Position = newPosition.Clone();
        fp.Orientation = new Angle { ValueDegrees = NormalizeDegrees(newAngleDegrees) };

        foreach (var field in new[] { fp.ReferenceField, fp.ValueField, fp.DatasheetField, fp.DescriptionField })
            TransformBoardText(field?.Text, t);

        if (fp.Definition is null) return;
        for (var i = 0; i < items.Count; i++)
        {
            if (Handlers.TryGetValue(TypeName(items[i]), out var handler))
                items[i] = handler(items[i], t);
        }
    }

    private static readonly Dictionary<string, Func<Any, Transform, Any>> Handlers = new()
    {
        ["kiapi.board.types.Pad"] = (a, t) => Edit<Pad>(a, pad =>
        {
            pad.Position = t.Point(pad.Position);
            if (pad.PadStack?.Angle is { } angle) angle.ValueDegrees = t.Angle(angle.ValueDegrees);
        }),
        ["kiapi.board.types.BoardGraphicShape"] = (a, t) => Edit<BoardGraphicShape>(a, s => TransformShape(s.Shape, t)),
        ["kiapi.board.types.BoardText"] = (a, t) => Edit<BoardText>(a, text => TransformBoardText(text, t)),
        ["kiapi.board.types.Field"] = (a, t) => Edit<Field>(a, f => TransformBoardText(f.Text, t)),
        ["kiapi.board.types.BoardTextBox"] = (a, t) => Edit<BoardTextBox>(a, b =>
        {
            if (b.Textbox is not { } box) return;
            box.TopLeft = t.Point(box.TopLeft);
            box.BottomRight = t.Point(box.BottomRight);
            if (box.Attributes?.Angle is { } angle) angle.ValueDegrees = t.Angle(angle.ValueDegrees);
        }),
        ["kiapi.board.types.Zone"] = (a, t) => Edit<Zone>(a, z =>
        {
            TransformPolySet(z.Outline, t);
            foreach (var filled in z.FilledPolygons) TransformPolySet(filled.Shapes, t);
        }),
        ["kiapi.board.types.Barcode"] = (a, t) => Edit<Barcode>(a, b =>
        {
            b.Position = t.Point(b.Position);
            if (b.Orientation is { } angle) angle.ValueDegrees = t.Angle(angle.ValueDegrees);
        }),
        ["kiapi.board.types.ReferencePoint"] = (a, t) => Edit<ReferencePoint>(a, p => p.Position = t.Point(p.Position)),
    };

    private static void TransformBoardText(BoardText? text, Transform t)
    {
        if (text?.Text is not { } inner) return;
        inner.Position = t.Point(inner.Position);
        if (inner.Attributes?.Angle is { } angle) angle.ValueDegrees = t.Angle(angle.ValueDegrees);
    }

    private static void TransformShape(GraphicShape? shape, Transform t)
    {
        if (shape is null) return;
        switch (shape.GeometryCase)
        {
            case GraphicShape.GeometryOneofCase.Segment:
                shape.Segment.Start = t.Point(shape.Segment.Start);
                shape.Segment.End = t.Point(shape.Segment.End);
                break;
            case GraphicShape.GeometryOneofCase.Arc:
                shape.Arc.Start = t.Point(shape.Arc.Start);
                shape.Arc.Mid = t.Point(shape.Arc.Mid);
                shape.Arc.End = t.Point(shape.Arc.End);
                break;
            case GraphicShape.GeometryOneofCase.Circle:
                shape.Circle.Center = t.Point(shape.Circle.Center);
                shape.Circle.RadiusPoint = t.Point(shape.Circle.RadiusPoint);
                break;
            case GraphicShape.GeometryOneofCase.Bezier:
                shape.Bezier.Start = t.Point(shape.Bezier.Start);
                shape.Bezier.Control1 = t.Point(shape.Bezier.Control1);
                shape.Bezier.Control2 = t.Point(shape.Bezier.Control2);
                shape.Bezier.End = t.Point(shape.Bezier.End);
                break;
            case GraphicShape.GeometryOneofCase.Polygon:
                TransformPolySet(shape.Polygon, t);
                break;
            case GraphicShape.GeometryOneofCase.Rectangle:
                var r = shape.Rectangle;
                if (t.IsQuarterTurn)
                {
                    // Same as KiCad: rotate both corners; the rectangle stays a rectangle.
                    r.TopLeft = t.Point(r.TopLeft);
                    r.BottomRight = t.Point(r.BottomRight);
                }
                else
                {
                    // A rectangle turned by another angle is no longer axis-aligned: KiCad makes it a polygon.
                    var (a, b) = (r.TopLeft ?? new Vector2(), r.BottomRight ?? new Vector2());
                    var outline = new PolyLine { Closed = true };
                    foreach (var corner in new[]
                             {
                                 new Vector2 { XNm = a.XNm, YNm = a.YNm }, new Vector2 { XNm = b.XNm, YNm = a.YNm },
                                 new Vector2 { XNm = b.XNm, YNm = b.YNm }, new Vector2 { XNm = a.XNm, YNm = b.YNm },
                             })
                        outline.Nodes.Add(new PolyLineNode { Point = t.Point(corner) });
                    shape.Polygon = new PolySet { Polygons = { new PolygonWithHoles { Outline = outline } } };
                }
                break;
        }
    }

    private static void TransformPolySet(PolySet? set, Transform t)
    {
        if (set is null) return;
        foreach (var polygon in set.Polygons)
        {
            TransformPolyLine(polygon.Outline, t);
            foreach (var hole in polygon.Holes) TransformPolyLine(hole, t);
        }
    }

    private static void TransformPolyLine(PolyLine? line, Transform t)
    {
        if (line is null) return;
        foreach (var node in line.Nodes)
        {
            if (node.GeometryCase == PolyLineNode.GeometryOneofCase.Point)
                node.Point = t.Point(node.Point);
            else if (node.GeometryCase == PolyLineNode.GeometryOneofCase.Arc)
            {
                node.Arc.Start = t.Point(node.Arc.Start);
                node.Arc.Mid = t.Point(node.Arc.Mid);
                node.Arc.End = t.Point(node.Arc.End);
            }
        }
    }

    private static Any Edit<T>(Any any, Action<T> edit) where T : IMessage<T>, new()
    {
        var message = any.Unpack<T>(); // fields not in our .proto are kept as unknown fields and re-sent
        edit(message);
        return Any.Pack(message);
    }

    private static string TypeName(Any any) =>
        any.TypeUrl.StartsWith(TypePrefix, StringComparison.Ordinal) ? any.TypeUrl[TypePrefix.Length..] : any.TypeUrl;

    public static double NormalizeDegrees(double d)
    {
        d %= 360;
        if (d > 180) d -= 360;
        if (d <= -180) d += 360;
        return d;
    }

    /// <summary>
    /// p' = R(delta) * (p - origin) + target, with KiCad's rotation convention
    /// (y points down; positive angles turn counter-clockwise on screen).
    /// </summary>
    private sealed class Transform(Vector2 origin, Vector2 target, double deltaDegrees)
    {
        private readonly double _cos = Cos(deltaDegrees);
        private readonly double _sin = Sin(deltaDegrees);

        public bool IsQuarterTurn { get; } = Math.Abs(deltaDegrees % 90) < 1e-9;

        public Vector2 Point(Vector2? p)
        {
            p ??= new Vector2();
            double x = p.XNm - origin.XNm, y = p.YNm - origin.YNm;
            return new Vector2
            {
                XNm = (long)Math.Round(x * _cos + y * _sin) + target.XNm,
                YNm = (long)Math.Round(-x * _sin + y * _cos) + target.YNm,
            };
        }

        public double Angle(double degrees) => NormalizeDegrees(degrees + deltaDegrees);

        // Exact values for quarter turns, so 90° rotations land on whole nanometres.
        private static double Cos(double d) => (NormalizeDegrees(d) switch { 0 => 1, 90 => 0, 180 => -1, -90 => 0, _ => double.NaN }) is var v && !double.IsNaN(v) ? v : Math.Cos(d * Math.PI / 180);
        private static double Sin(double d) => (NormalizeDegrees(d) switch { 0 => 0, 90 => 1, 180 => 0, -90 => -1, _ => double.NaN }) is var v && !double.IsNaN(v) ? v : Math.Sin(d * Math.PI / 180);
    }
}
