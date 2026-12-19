using Google.Protobuf;
using Kiapi.Board.Types;
using Kiapi.Common.Types;
using KiCad_MCP_NET.Ipc;
using Any = Google.Protobuf.WellKnownTypes.Any;

namespace KiCad_MCP_NET.Tests;

public class FootprintTransformTests
{
    private const long Mm = 1_000_000;

    private static Vector2 V(double xMm, double yMm) => new() { XNm = (long)Math.Round(xMm * Mm), YNm = (long)Math.Round(yMm * Mm) };

    /// <summary>The footprint origin used by most tests.</summary>
    private static readonly Vector2 Origin = V(100, 50);

    /// <summary>A point given relative to <see cref="Origin"/>.</summary>
    private static Vector2 At(double dxMm, double dyMm) => V(100 + dxMm, 50 + dyMm);

    /// <summary>
    /// Where KiCad puts a point when the footprint turns by <paramref name="deg"/> about <paramref name="origin"/>
    /// and moves to <paramref name="target"/>: x' = x·cos + y·sin, y' = −x·sin + y·cos (y points down).
    /// </summary>
    private static (double X, double Y) Expected(Vector2 p, Vector2 origin, Vector2 target, double deg)
    {
        double r = deg * Math.PI / 180, x = p.XNm - origin.XNm, y = p.YNm - origin.YNm;
        return (x * Math.Cos(r) + y * Math.Sin(r) + target.XNm, -x * Math.Sin(r) + y * Math.Cos(r) + target.YNm);
    }

    private static void AssertNear((double X, double Y) expected, Vector2 actual, string what)
    {
        Assert.True(Math.Abs(expected.X - actual.XNm) <= 1 && Math.Abs(expected.Y - actual.YNm) <= 1,
            $"{what}: expected ({expected.X:0}, {expected.Y:0}) nm, got ({actual.XNm}, {actual.YNm}) nm");
    }

    private static FootprintInstance Footprint(double angle = 0, params IMessage[] items)
    {
        var fp = new FootprintInstance
        {
            Position = Origin.Clone(),
            Orientation = new Angle { ValueDegrees = angle },
            Definition = new Footprint(),
            ReferenceField = new Field { Text = new BoardText { Text = new Text { Position = At(0, -3), Text_ = "U1", Attributes = new TextAttributes { Angle = new Angle { ValueDegrees = angle } } } } },
            ValueField = new Field { Text = new BoardText { Text = new Text { Position = At(0, 3), Text_ = "Part" } } },
        };
        foreach (var item in items) fp.Definition.Items.Add(Any.Pack(item));
        return fp;
    }

    private static T Item<T>(FootprintInstance fp, int index) where T : IMessage<T>, new() => fp.Definition.Items[index].Unpack<T>();

    private static Pad Pad(double dx, double dy, double angle = 0) =>
        new() { Number = "1", Position = At(dx, dy), PadStack = new PadStack { Angle = new Angle { ValueDegrees = angle } } };

    private static BoardGraphicShape Shape(GraphicShape shape) => new() { Shape = shape, Layer = BoardLayer.BlFSilkS };

    // ---- KiCad's rotation convention, checked against hand-worked values ----

    [Fact]
    public void Rotate90_TurnsCounterClockwiseOnScreen()
    {
        // A pad 1 mm right of the origin ends up 1 mm above it (y points down) after +90°.
        var fp = Footprint(0, Pad(1, 0));
        FootprintTransform.Apply(fp, Origin, 90);

        Assert.Equal(At(0, -1), Item<Pad>(fp, 0).Position);
        Assert.Equal(90, Item<Pad>(fp, 0).PadStack.Angle.ValueDegrees);
        Assert.Equal(90, fp.Orientation.ValueDegrees);
    }

    [Fact]
    public void Rotate180_MirrorsThroughTheOrigin()
    {
        var fp = Footprint(0, Pad(2, 1));
        FootprintTransform.Apply(fp, Origin, 180);
        Assert.Equal(At(-2, -1), Item<Pad>(fp, 0).Position);
    }

    [Fact]
    public void MoveOnly_ShiftsEveryChildByTheSameOffset()
    {
        var fp = Footprint(0, Pad(1, 2), Shape(new GraphicShape { Segment = new GraphicSegmentAttributes { Start = At(-1, -1), End = At(1, 1) } }));
        var target = V(110, 45);
        FootprintTransform.Apply(fp, target, 0);

        Assert.Equal(V(111, 47), Item<Pad>(fp, 0).Position);
        var segment = Item<BoardGraphicShape>(fp, 1).Shape.Segment;
        Assert.Equal(V(109, 44), segment.Start);
        Assert.Equal(V(111, 46), segment.End);
        Assert.Equal(V(110, 42), fp.ReferenceField.Text.Text.Position);
        Assert.Equal(target, fp.Position);
    }

    // ---- Every supported item type follows the footprint ----

    public static TheoryData<double> Angles => new() { 0, 90, 180, -90, 30, 45, -135 };

    [Theory]
    [MemberData(nameof(Angles))]
    public void EveryItemType_FollowsRotationAndMove(double angle)
    {
        var polygon = new PolySet
        {
            Polygons =
            {
                new PolygonWithHoles
                {
                    Outline = new PolyLine
                    {
                        Closed = true,
                        Nodes =
                        {
                            new PolyLineNode { Point = At(-2, -2) },
                            new PolyLineNode { Arc = new ArcStartMidEnd { Start = At(2, -2), Mid = At(3, 0), End = At(2, 2) } },
                            new PolyLineNode { Point = At(-2, 2) },
                        },
                    },
                    Holes = { new PolyLine { Closed = true, Nodes = { new PolyLineNode { Point = At(0, 0) }, new PolyLineNode { Point = At(0.5, 0) }, new PolyLineNode { Point = At(0, 0.5) } } } },
                },
            },
        };
        var fp = Footprint(10,
            Pad(-1.27, 0.5, 10),
            Shape(new GraphicShape { Segment = new GraphicSegmentAttributes { Start = At(-3, -1), End = At(3, -1) } }),
            Shape(new GraphicShape { Arc = new GraphicArcAttributes { Start = At(1, -2), Mid = At(0, -3), End = At(-1, -2) } }),
            Shape(new GraphicShape { Circle = new GraphicCircleAttributes { Center = At(2, 2), RadiusPoint = At(2.5, 2) } }),
            Shape(new GraphicShape { Bezier = new GraphicBezierAttributes { Start = At(-3, 2), Control1 = At(-1, 5), Control2 = At(1, -1), End = At(3, 2) } }),
            Shape(new GraphicShape { Polygon = polygon.Clone() }),
            new BoardText { Text = new Text { Position = At(0, 4), Text_ = "${REFERENCE}", Attributes = new TextAttributes { Angle = new Angle { ValueDegrees = 10 } } } },
            new Field { Text = new BoardText { Text = new Text { Position = At(1, 4), Text_ = "field" } } },
            new Zone { Outline = polygon.Clone(), FilledPolygons = { new ZoneFilledPolygons { Layer = BoardLayer.BlFCu, Shapes = polygon.Clone() } } },
            new Barcode { Position = At(2.5, 0.5), Orientation = new Angle { ValueDegrees = 10 } },
            new ReferencePoint { Position = At(3.81, 3.81) });
        var before = fp.Clone();
        var target = V(120, 60);

        FootprintTransform.Apply(fp, target, 10 + angle);

        void Check(Vector2 old, Vector2 now, string what) => AssertNear(Expected(old, Origin, target, angle), now, what);
        double Turned(double a) => FootprintTransform.NormalizeDegrees(a + angle);

        Assert.Equal(target, fp.Position);
        Assert.Equal(Turned(10), fp.Orientation.ValueDegrees, 9);
        Check(before.ReferenceField.Text.Text.Position, fp.ReferenceField.Text.Text.Position, "reference field");
        Assert.Equal(Turned(10), fp.ReferenceField.Text.Text.Attributes.Angle.ValueDegrees, 9);
        Check(before.ValueField.Text.Text.Position, fp.ValueField.Text.Text.Position, "value field");

        Check(Item<Pad>(before, 0).Position, Item<Pad>(fp, 0).Position, "pad");
        Assert.Equal(Turned(10), Item<Pad>(fp, 0).PadStack.Angle.ValueDegrees, 9);

        var seg = (Item<BoardGraphicShape>(before, 1).Shape.Segment, Item<BoardGraphicShape>(fp, 1).Shape.Segment);
        Check(seg.Item1.Start, seg.Item2.Start, "segment start");
        Check(seg.Item1.End, seg.Item2.End, "segment end");

        var arc = (Item<BoardGraphicShape>(before, 2).Shape.Arc, Item<BoardGraphicShape>(fp, 2).Shape.Arc);
        Check(arc.Item1.Start, arc.Item2.Start, "arc start");
        Check(arc.Item1.Mid, arc.Item2.Mid, "arc mid");
        Check(arc.Item1.End, arc.Item2.End, "arc end");

        var circle = (Item<BoardGraphicShape>(before, 3).Shape.Circle, Item<BoardGraphicShape>(fp, 3).Shape.Circle);
        Check(circle.Item1.Center, circle.Item2.Center, "circle center");
        Check(circle.Item1.RadiusPoint, circle.Item2.RadiusPoint, "circle radius point");

        var bezier = (Item<BoardGraphicShape>(before, 4).Shape.Bezier, Item<BoardGraphicShape>(fp, 4).Shape.Bezier);
        Check(bezier.Item1.Start, bezier.Item2.Start, "bezier start");
        Check(bezier.Item1.Control1, bezier.Item2.Control1, "bezier control 1");
        Check(bezier.Item1.Control2, bezier.Item2.Control2, "bezier control 2");
        Check(bezier.Item1.End, bezier.Item2.End, "bezier end");

        CheckPolySet(Item<BoardGraphicShape>(before, 5).Shape.Polygon, Item<BoardGraphicShape>(fp, 5).Shape.Polygon, "graphic polygon");

        var text = (Item<BoardText>(before, 6).Text, Item<BoardText>(fp, 6).Text);
        Check(text.Item1.Position, text.Item2.Position, "text");
        Assert.Equal(Turned(10), text.Item2.Attributes.Angle.ValueDegrees, 9);
        Check(Item<Field>(before, 7).Text.Text.Position, Item<Field>(fp, 7).Text.Text.Position, "field item");

        CheckPolySet(Item<Zone>(before, 8).Outline, Item<Zone>(fp, 8).Outline, "zone outline");
        CheckPolySet(Item<Zone>(before, 8).FilledPolygons[0].Shapes, Item<Zone>(fp, 8).FilledPolygons[0].Shapes, "zone fill");

        Check(Item<Barcode>(before, 9).Position, Item<Barcode>(fp, 9).Position, "barcode");
        Assert.Equal(Turned(10), Item<Barcode>(fp, 9).Orientation.ValueDegrees, 9);
        Check(Item<ReferencePoint>(before, 10).Position, Item<ReferencePoint>(fp, 10).Position, "reference point");

        void CheckPolySet(PolySet old, PolySet now, string what)
        {
            Assert.Equal(old.Polygons.Count, now.Polygons.Count);
            var lines = old.Polygons.SelectMany(p => p.Holes.Prepend(p.Outline)).Zip(now.Polygons.SelectMany(p => p.Holes.Prepend(p.Outline)));
            foreach (var (a, b) in lines)
            {
                Assert.Equal(a.Nodes.Count, b.Nodes.Count);
                foreach (var (n, m) in a.Nodes.Zip(b.Nodes))
                {
                    Assert.Equal(n.GeometryCase, m.GeometryCase);
                    if (n.GeometryCase == PolyLineNode.GeometryOneofCase.Point) Check(n.Point, m.Point, what);
                    else
                    {
                        Check(n.Arc.Start, m.Arc.Start, what + " arc start");
                        Check(n.Arc.Mid, m.Arc.Mid, what + " arc mid");
                        Check(n.Arc.End, m.Arc.End, what + " arc end");
                    }
                }
            }
        }
    }

    [Fact]
    public void FourQuarterTurns_ReturnToTheExactStart()
    {
        var fp = Footprint(0, Pad(1.27, -0.635), Shape(new GraphicShape { Circle = new GraphicCircleAttributes { Center = At(0.3, 0.7), RadiusPoint = At(1.1, 0.7) } }));
        var start = fp.Clone();

        for (var i = 1; i <= 4; i++) FootprintTransform.Apply(fp, Origin, i * 90);

        Assert.Equal(start.Definition, fp.Definition);
        Assert.Equal(start.ReferenceField, fp.ReferenceField);
    }

    // ---- Rectangles ----

    private static BoardGraphicShape Rectangle(double cornerRadiusMm = 0) => Shape(new GraphicShape
    {
        Rectangle = new GraphicRectangleAttributes
        {
            TopLeft = At(-2, -1),
            BottomRight = At(2, 1),
            CornerRadius = new Distance { ValueNm = (long)(cornerRadiusMm * Mm) },
        },
    });

    [Fact]
    public void Rectangle_QuarterTurn_StaysARectangle()
    {
        var fp = Footprint(0, Rectangle());
        FootprintTransform.Apply(fp, Origin, 90);

        var rect = Item<BoardGraphicShape>(fp, 0).Shape;
        Assert.Equal(GraphicShape.GeometryOneofCase.Rectangle, rect.GeometryCase);
        Assert.Equal(At(-1, 2), rect.Rectangle.TopLeft);
        Assert.Equal(At(1, -2), rect.Rectangle.BottomRight);
    }

    [Fact]
    public void Rectangle_OtherAngle_BecomesAPolygonWithTheTurnedCorners()
    {
        var fp = Footprint(0, Rectangle());
        FootprintTransform.Apply(fp, Origin, 45);

        var shape = Item<BoardGraphicShape>(fp, 0).Shape;
        Assert.Equal(GraphicShape.GeometryOneofCase.Polygon, shape.GeometryCase);
        var outline = Assert.Single(shape.Polygon.Polygons).Outline;
        Assert.True(outline.Closed);
        var corners = new[] { At(-2, -1), At(2, -1), At(2, 1), At(-2, 1) };
        Assert.Equal(corners.Length, outline.Nodes.Count);
        foreach (var (corner, node) in corners.Zip(outline.Nodes))
            AssertNear(Expected(corner, Origin, Origin, 45), node.Point, "corner");
    }

    [Fact]
    public void RoundedRectangle_OtherAngle_IsRefusedAndNothingChanges()
    {
        var fp = Footprint(0, Pad(1, 0), Rectangle(cornerRadiusMm: 0.5));
        var before = fp.Clone();

        var ex = Assert.Throws<InvalidOperationException>(() => FootprintTransform.Apply(fp, V(0, 0), 45));
        Assert.Contains("rounded rectangle", ex.Message);
        Assert.Equal(before, fp);
    }

    [Fact]
    public void RoundedRectangle_QuarterTurn_IsAllowed()
    {
        var fp = Footprint(0, Rectangle(cornerRadiusMm: 0.5));
        FootprintTransform.Apply(fp, Origin, -90);
        Assert.Equal(0.5 * Mm, Item<BoardGraphicShape>(fp, 0).Shape.Rectangle.CornerRadius.ValueNm);
    }

    // ---- Text boxes ----

    private static BoardTextBox TextBox(bool border) => new()
    {
        Textbox = new TextBox { TopLeft = At(-2, 1), BottomRight = At(2, 3), BorderEnabled = border, Attributes = new TextAttributes { Angle = new Angle() } },
    };

    [Fact]
    public void BorderlessTextBox_QuarterTurn_Moves()
    {
        var fp = Footprint(0, TextBox(border: false));
        FootprintTransform.Apply(fp, Origin, 90);

        var box = Item<BoardTextBox>(fp, 0).Textbox;
        Assert.Equal(At(1, 2), box.TopLeft);
        Assert.Equal(At(3, -2), box.BottomRight);
        Assert.Equal(90, box.Attributes.Angle.ValueDegrees);
    }

    [Fact]
    public void TextBox_OtherAngle_IsRefused()
    {
        var fp = Footprint(0, TextBox(border: false));
        var ex = Assert.Throws<InvalidOperationException>(() => FootprintTransform.Apply(fp, Origin, 30));
        Assert.Contains("90° steps", ex.Message);
    }

    [Fact]
    public void BorderedTextBox_IsRefusedEvenForAPlainMove()
    {
        // KiCad's API does not carry the border's width and style, so any rebuild would reset them.
        var fp = Footprint(0, TextBox(border: true));
        var before = fp.Clone();

        var ex = Assert.Throws<InvalidOperationException>(() => FootprintTransform.Apply(fp, V(101, 50), 0));
        Assert.Contains("border", ex.Message);
        Assert.Equal(before, fp);
    }

    // ---- Items the server does not handle ----

    [Fact]
    public void UnknownItemType_IsRefusedAndNothingChanges()
    {
        var fp = Footprint(0, Pad(1, 0));
        fp.Definition.Items.Add(new Any { TypeUrl = "type.googleapis.com/kiapi.board.types.Dimension", Value = ByteString.Empty });
        var before = fp.Clone();

        var ex = Assert.Throws<InvalidOperationException>(() => FootprintTransform.Apply(fp, V(0, 0), 90));
        Assert.Contains("Dimension", ex.Message);
        Assert.Equal(before, fp);
    }

    [Theory]
    [InlineData("kiapi.board.types.Group")]
    [InlineData("kiapi.board.types.Footprint3DModel")]
    public void ItemsWithoutAbsoluteGeometry_PassThroughUnchanged(string type)
    {
        var raw = new Any { TypeUrl = "type.googleapis.com/" + type, Value = ByteString.CopyFrom(1, 2, 3) };
        var fp = Footprint(0);
        fp.Definition.Items.Add(raw.Clone());

        FootprintTransform.Apply(fp, V(0, 0), 90);

        Assert.Equal(raw, fp.Definition.Items[0]);
    }

    [Fact]
    public void FieldsMissingFromOurProto_AreSentBackToKiCad()
    {
        // The hand-written .proto files cover only what the server reads. KiCad's other fields arrive as
        // unknown fields and must survive the edit, or KiCad would reset them when it rebuilds the footprint.
        var pad = Pad(1, 0);
        byte[] unknownField = [0x98, 0x06, 0x2A]; // field 99, varint 42
        var bytes = pad.ToByteArray().Concat(unknownField).ToArray();
        var fp = Footprint(0);
        fp.Definition.Items.Add(new Any { TypeUrl = "type.googleapis.com/kiapi.board.types.Pad", Value = ByteString.CopyFrom(bytes) });

        FootprintTransform.Apply(fp, Origin, 90);

        var sent = fp.Definition.Items[0].Value.ToByteArray();
        Assert.Equal(At(0, -1), Item<Pad>(fp, 0).Position);
        Assert.True(Contains(sent, unknownField), "the unknown field was dropped");

        static bool Contains(byte[] haystack, byte[] needle) =>
            Enumerable.Range(0, haystack.Length - needle.Length + 1).Any(i => haystack.AsSpan(i, needle.Length).SequenceEqual(needle));
    }

    // ---- Angles ----

    [Theory]
    [InlineData(0, 0)]
    [InlineData(180, 180)]
    [InlineData(-180, 180)]
    [InlineData(270, -90)]
    [InlineData(-270, 90)]
    [InlineData(450, 90)]
    [InlineData(-720, 0)]
    [InlineData(359.5, -0.5)]
    public void NormalizeDegrees_ReturnsAnAngleInMinus180To180(double input, double expected)
    {
        Assert.Equal(expected, FootprintTransform.NormalizeDegrees(input), 9);
    }
}
