using LocalSearch.Core.Model;
using LocalSearch.Core.Query;

namespace LocalSearch.Tests.Core;

public class QueryInterpreterTests
{
    private static readonly QueryInterpreter Interpreter = new(() => new DateOnly(2026, 12, 2));

    [Fact]
    public void Natural_image_request_extracts_kind_and_description()
    {
        var p = Interpreter.Interpret("help me find an image that 2 adults holding a baby sitting on a sofa");
        Assert.Contains(ItemKind.Image, p.Kinds);
        Assert.Equal("2 adults holding a baby sitting on a sofa", p.SemanticText);
        Assert.True(p.IsNatural);
    }

    [Fact]
    public void Plain_filename_stays_lexical()
    {
        var p = Interpreter.Interpret("budget_2018.xlsx");
        Assert.Null(p.SemanticText);
        Assert.Contains("budget_2018.xlsx", p.Terms);
        Assert.False(p.IsNatural);
        Assert.Empty(p.Kinds);
    }

    [Theory]
    [InlineData("photos from last summer", 2025, 6, 1, 2025, 8, 31)]
    [InlineData("pdf invoices from 2018", 2018, 1, 1, 2018, 12, 31)]
    [InlineData("pictures taken in march 2019", 2019, 3, 1, 2019, 3, 31)]
    [InlineData("去年的照片", 2025, 1, 1, 2025, 12, 31)]
    [InlineData("2017年3月的截图", 2017, 3, 1, 2017, 3, 31)]
    [InlineData("documents from last month", 2026, 11, 1, 2026, 11, 30)]
    public void Dates_are_resolved(string q, int y1, int m1, int d1, int y2, int m2, int d2)
    {
        var p = Interpreter.Interpret(q);
        Assert.NotNull(p.Date);
        Assert.Equal(new DateOnly(y1, m1, d1), p.Date!.From);
        Assert.Equal(new DateOnly(y2, m2, d2), p.Date.To);
    }

    [Fact]
    public void Pdf_word_sets_extension()
    {
        var p = Interpreter.Interpret("pdf invoices from 2018");
        Assert.Contains("pdf", p.Extensions);
        Assert.Equal("invoices", p.SemanticText);
    }

    [Fact]
    public void Explicit_syntax_is_honored()
    {
        var p = Interpreter.Interpret("ext:docx after:2019 in:\"Work Stuff\" \"exact phrase\" -draft report");
        Assert.Contains("docx", p.Extensions);
        Assert.Equal(new DateOnly(2020, 1, 1), p.Date!.From);
        Assert.Equal("Work Stuff", p.Folder);
        Assert.Contains("exact phrase", p.Phrases);
        Assert.Contains("draft", p.Excluded);
    }

    [Fact]
    public void Chinese_request_detects_kind_and_strips_filler()
    {
        var p = Interpreter.Interpret("帮我找海边日落的照片");
        Assert.Contains(ItemKind.Image, p.Kinds);
        Assert.Equal("海边日落", p.SemanticText);
        Assert.True(p.Confidence < 0.7);
    }

    [Fact]
    public void Screenshot_keeps_visual_concept()
    {
        var p = Interpreter.Interpret("screenshots with error messages");
        Assert.Contains(ItemKind.Image, p.Kinds);
        Assert.Contains("screenshot", p.SemanticText);
    }

    [Fact]
    public void Folder_hint_and_sort()
    {
        var p = Interpreter.Interpret("latest slides in the Teaching folder");
        Assert.Equal(SortOrder.Newest, p.Sort);
        Assert.Equal("teaching", p.Folder);
        Assert.Contains(ItemKind.Presentation, p.Kinds);
    }

    [Fact]
    public void Long_query_is_truncated_and_never_throws()
    {
        var p = Interpreter.Interpret(new string('x', 5000) + " \"unterminated");
        Assert.True(p.Raw.Length <= QueryInterpreter.MaxQueryLength);
    }

    [Theory]
    [InlineData("a microscope image of cells", "a microscope image of cells")]
    [InlineData("a group photo of people smiling", "a group photo of people smiling")]
    public void Kind_words_inside_a_description_are_kept(string q, string semantic)
    {
        var p = Interpreter.Interpret(q);
        Assert.Contains(ItemKind.Image, p.Kinds);
        Assert.Equal(semantic, p.SemanticText);
    }
}
