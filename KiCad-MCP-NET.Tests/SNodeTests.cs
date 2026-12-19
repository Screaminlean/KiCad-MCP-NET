using KiCad_MCP_NET.SExpr;

namespace KiCad_MCP_NET.Tests;

public class SNodeTests
{
    private const string Sample = """
        (kicad_sch
        	(version 20250114)
        	(symbol
        		(lib_id "Device:R")
        		(property "Reference" "R1"
        			(at 1.5 -2 0)
        		)
        		(property "Value" "say \"hi\" \\ there\nline 2")
        	)
        )
        """;

    [Fact]
    public void Parse_ReadsListsSymbolsAndStrings()
    {
        var root = SNode.Parse(Sample);

        Assert.Equal("kicad_sch", root.Head);
        Assert.Equal("20250114", root.Get("version"));
        var symbol = Assert.Single(root.Children("symbol"));
        Assert.Equal("Device:R", symbol.Get("lib_id"));

        var reference = symbol.Children("property").First();
        Assert.Equal(SKind.String, reference.Items[1].Kind);
        Assert.Equal("Reference", reference.Arg(1));
        Assert.Equal("R1", reference.Arg(2));
        Assert.Equal(SKind.Symbol, reference.Child("at")!.Items[2].Kind);
        Assert.Equal("-2", reference.Child("at")!.Arg(2));
        Assert.Null(reference.Arg(3)); // (at ...) is a list, not an atom
    }

    [Fact]
    public void Parse_UnescapesStrings()
    {
        var value = SNode.Parse(Sample).Child("symbol")!.Children("property").Last().Arg(2);
        Assert.Equal("say \"hi\" \\ there\nline 2", value);
    }

    [Fact]
    public void Spans_PointAtTheExactSourceText()
    {
        var root = SNode.Parse(Sample);
        var reference = root.Child("symbol")!.Children("property").First();

        Assert.Equal("\"R1\"", Sample[reference.Items[2].Start..reference.Items[2].End]);
        Assert.StartsWith("(property \"Reference\"", Sample[reference.Start..reference.End]);
        Assert.EndsWith(")", Sample[reference.Start..reference.End]);
        Assert.Equal(Sample.TrimEnd().Length, root.End);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("with \"quotes\"")]
    [InlineData(@"back\slash")]
    [InlineData("two\nlines")]
    [InlineData("µ Ω ±5%")]
    [InlineData("")]
    public void Quote_RoundTripsThroughParse(string value)
    {
        var parsed = SNode.Parse($"(property \"x\" {SNode.Quote(value)})");
        Assert.Equal(value, parsed.Arg(2));
    }

    [Fact]
    public void Quote_DropsCarriageReturns()
    {
        Assert.Equal("\"a\\nb\"", SNode.Quote("a\r\nb"));
    }

    [Theory]
    [InlineData("", "expected '('")]
    [InlineData("symbol", "expected '('")]
    [InlineData("(a (b)", "Unclosed")]
    [InlineData("(a \"unterminated)", "Unterminated string")]
    [InlineData("(a ))", null)] // trailing text after the root is ignored
    public void Parse_RejectsMalformedInput(string text, string? message)
    {
        if (message is null)
        {
            Assert.Equal("a", SNode.Parse(text).Head);
            return;
        }
        var ex = Assert.Throws<FormatException>(() => SNode.Parse(text));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void TextEdits_ApplyInSourceOrderWhateverTheOrderAdded()
    {
        var edits = new TextEdits("0123456789");
        edits.Replace(7, 9, "BB");
        edits.Insert(0, "<");
        edits.Replace(2, 4, "A");

        Assert.Equal("<01A456BB9", edits.Apply());
    }

    [Fact]
    public void TextEdits_RefuseOverlaps()
    {
        var edits = new TextEdits("0123456789");
        edits.Replace(2, 5, "x");
        edits.Replace(4, 6, "y");

        Assert.Throws<InvalidOperationException>(() => edits.Apply());
    }

    [Fact]
    public void TextEdits_WithNoEdits_ReturnTheSourceUnchanged()
    {
        Assert.Equal(Sample, new TextEdits(Sample).Apply());
    }
}
