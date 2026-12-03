using LocalSearch.AI.Llm;
using LocalSearch.Core.Model;
using LocalSearch.Core.Query;

namespace LocalSearch.Tests.AI;

public class PlanJsonTests
{
    private static readonly QueryPlan Rules = new QueryInterpreter(() => new DateOnly(2026, 12, 2)).Interpret("帮我找去年夏天海边的照片");

    [Fact]
    public void Merges_llm_plan_and_cleans_semantic()
    {
        var p = PlanJson.Merge("""{"intent":"image","semantic":"photos of the seaside at sunset","keywords":[],"file_types":[],"date_from":"2025-06-01","date_to":"2025-08-31","folder_hint":"","sort":"relevance"}""", Rules)!;
        Assert.Equal("llm", p.Source);
        Assert.Equal("the seaside at sunset", p.SemanticText);
        Assert.Contains(ItemKind.Image, p.Kinds);
        Assert.Equal(new DateOnly(2025, 6, 1), p.Date!.From);
        Assert.Contains(p.Chips, c => c.Type == ChipType.Semantic);
    }

    [Fact]
    public void Rejects_garbage_and_fixes_bad_values()
    {
        Assert.Null(PlanJson.Merge("not json", Rules));
        var p = PlanJson.Merge("""{"intent":"document","semantic":"","keywords":["Acme"],"file_types":["pptx","../x"],"date_from":"2021-13-40","date_to":"2020-01-01","folder_hint":"","sort":"weird"}""", Rules)!;
        Assert.Empty(p.Kinds);
        Assert.Equal(["pptx"], p.Extensions);
        Assert.Null(p.Date!.From);
        Assert.Equal(SortOrder.Relevance, p.Sort);
        Assert.Equal(["acme"], p.Terms);
    }
}
