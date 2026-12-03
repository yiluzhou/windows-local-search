using LocalSearch.Core.Search;
using LocalSearch.Core.Text;

namespace LocalSearch.Tests.Core;

public class TextAndFusionTests
{
    [Fact]
    public void Cjk_runs_become_bigrams()
    {
        Assert.Equal("hello  合同 同文 文件 ", TextNormalizer.ForIndex("hello 合同文件"));
        Assert.Equal(" 合 ", TextNormalizer.ForIndex("合"));
    }

    [Fact]
    public void Match_expression_quotes_user_input()
    {
        var m = TextNormalizer.BuildMatchExpression(["inv\"oice", "AND", "合同"], []);
        Assert.Equal("NEAR(\"inv\" \"oice\", 2) AND \"and\"* AND \"合同\"", m);
    }

    [Fact]
    public void Snippet_highlights_terms_without_markup()
    {
        var s = Snippets.Build("The quarterly Invoice is attached. Please pay the invoice soon.", ["invoice"]);
        Assert.Equal(2, s.Highlights.Count);
        Assert.Equal("Invoice", s.Text.Substring(s.Highlights[0].Start, s.Highlights[0].Length));
        Assert.DoesNotContain("<", s.Text);
    }

    [Fact]
    public void Fusion_rewards_agreement_between_channels()
    {
        var fused = Fusion.Combine(
        [
            new ChannelResult(Channel.Name, 1, [new ChannelHit(1, 10), new ChannelHit(2, 9)]),
            new ChannelResult(Channel.Visual, 1, [new ChannelHit(2, 0.3), new ChannelHit(3, 0.2)]),
        ]);
        Assert.Equal(2, fused[0].ItemId);
        Assert.Equal(2, fused[0].ByChannel.Count);
    }

    [Fact]
    public void Floor_keeps_hits_near_the_top()
    {
        var kept = Fusion.Floor([new ChannelHit(1, 0.12), new ChannelHit(2, 0.10), new ChannelHit(3, 0.05), new ChannelHit(4, 0.01)], 0.04, 0.04);
        Assert.Equal([1L, 2L], kept.Select(h => h.ItemId));
    }
}
