using System.Numerics;
using RetroQB.AI;

namespace RetroQB.Tests;

public class QuarterbackDecisionTests
{
    private static readonly ReceiverRead Downfield = new(0, new(25, 49), Vector2.Zero, true, false, Checkdown: false);
    private static readonly ReceiverRead Outlet = new(1, new(15, 34), Vector2.Zero, true, false);

    [Fact]
    public void ClosingPressureMakesTheQuarterbackFavorTheOutlet()
    {
        var view = new QuarterbackObservation(new(25, 25), 30, true, [Downfield, Outlet], [new(31, 25)],
            [new(new(31, 25), new(-10, 0))]);
        var ai = new QuarterbackAI();

        Assert.Equal(1, ai.Decide(view, .25f).ReceiverIndex);

        ai.Reset();
        Assert.Equal(0, ai.Decide(view with { Movement = [new(new(31, 25), new(10, 0))] }, .25f).ReceiverIndex);
    }

    [Fact]
    public void ThirdAndLongMakesTheQuarterbackFavorAThrowBeyondTheMarker()
    {
        var view = new QuarterbackObservation(new(25, 25), 30, true, [Downfield, Outlet], [new(28, 25)])
        {
            Down = 3,
            FirstDownLine = 42
        };

        Assert.Equal(0, new QuarterbackAI().Decide(view, .25f).ReceiverIndex);
        Assert.Equal(1, new QuarterbackAI().Decide(view with { Down = 1 }, .25f).ReceiverIndex);
    }

    [Fact]
    public void CleanPocketLetsTheQuarterbackPassUpAMarginalWindowAndContinueTheProgression()
    {
        var view = new QuarterbackObservation(new(25, 25), 30, true, [Downfield, Outlet], [new(28, 49)]);
        var ai = new QuarterbackAI();

        Assert.True(QuarterbackAI.IsOpen(view.Position, Downfield, view.Defenders));
        Assert.Null(ai.Decide(view, .25f).ReceiverIndex);
        Assert.Equal(1, ai.Decide(view, .25f).ReceiverIndex);
    }
}
