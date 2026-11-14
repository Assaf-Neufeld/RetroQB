using Raylib_cs;
using System.Numerics;
using RetroQB.Entities;
using RetroQB.Gameplay;

namespace RetroQB.Rendering;

public static class SpecialTeamsRenderer
{
    public static void Draw(SpecialTeamsPlay play, Color kickingColor, Color receivingColor, bool userReceiving, float handoffHighlight = 0)
    {
        foreach (var player in play.Coverage.Append(play.Kicker))
            PixelPlayerRenderer.Draw(Constants.WorldToScreen(player.Position), player.Velocity, player.Role, kickingColor, new(PlayerPose.Normal, 0, play.Seconds, player.Velocity));
        foreach (var player in play.Blockers.Append(play.Returner))
            PixelPlayerRenderer.Draw(Constants.WorldToScreen(player.Position), player.Velocity, player.Role, receivingColor, new(PlayerPose.Normal, 0, play.Seconds, player.Velocity));
        foreach (var player in play.ActiveReturnBlocks)
        {
            Vector2 point = Constants.WorldToScreen(player.Position);
            Raylib.DrawEllipseLines((int)point.X, (int)point.Y + 8, 11, 4, Palette.Cyan);
        }
        foreach (var (blocker, threat) in play.EngagedReturnBlockPairs)
            Raylib.DrawLineEx(Constants.WorldToScreen(blocker.Position) + new Vector2(0, 8),
                Constants.WorldToScreen(threat.Position) + new Vector2(0, 8), 2, Palette.Cyan);
        FootballRenderer.Draw(play.BallPosition, play.Phase == SpecialTeamsPhase.Flight ? System.Numerics.Vector2.UnitY : System.Numerics.Vector2.Zero,
            play.Phase == SpecialTeamsPhase.Return ? BallState.HeldByReceiver : BallState.InAir,
            play.BallHeight, play.Seconds, play.Phase == SpecialTeamsPhase.Return ? play.Returner.Position : null);
        if (userReceiving && play.Phase == SpecialTeamsPhase.Snap && play.BlockRush is { } rush)
        {
            DrawBlockCue(rush);
            return;
        }
        if (userReceiving && (play.DefenseCall is KickDefenseCall.ReturnLeft or KickDefenseCall.ReturnRight)
            && play.Phase is SpecialTeamsPhase.Setup or SpecialTeamsPhase.Flight)
        {
            var start = Constants.WorldToScreen(play.Returner.Position);
            var end = Constants.WorldToScreen(new(play.ReturnLaneX, play.Returner.Position.Y - 10));
            Gameplay.Controllers.DrawingController.DrawRetroRouteSegment(start, end, true, Palette.Cyan, 3, false);
        }
        var controlled = userReceiving ? play.Returner : play.Coverage[play.ControlledCoverageIndex];
        GameplayHud.ControlRing(controlled.Position, 14, handoffHighlight);
    }

    internal static void DrawReturnPreview(SpecialTeamsPlay play, KickDefenseCall call, Func<Vector2, Vector2> project)
    {
        foreach (var (blocker, landmark) in play.PreviewReturnBlocks(call))
        {
            var startPoint = project(blocker.Position);
            var blockPoint = project(landmark);
            var path = blockPoint - startPoint;
            if (path.LengthSquared() < 1) continue;
            Gameplay.Controllers.DrawingController.DrawRetroRouteSegment(startPoint, blockPoint,
                false, Raylib.Fade(Palette.Cyan, .65f), 2, true, .75f);
            var cap = Vector2.Normalize(new(-path.Y, path.X)) * 4;
            Raylib.DrawLineEx(blockPoint - cap, blockPoint + cap, 2, Palette.Cyan);
        }
        foreach (var blocker in play.Blockers)
            Raylib.DrawCircleV(project(blocker.Position), 3.5f, Palette.Cyan);
        var start = project(play.Returner.Position);
        var end = project(new(play.GetReturnLaneX(call), play.Returner.Position.Y - 13));
        Gameplay.Controllers.DrawingController.DrawRetroRouteSegment(start, end, true, Palette.Gold, 3, false);
        Raylib.DrawCircleV(start, 4, Palette.Gold);
    }

    internal static void DrawBlocker(KickBlockRush rush, Color color)
    {
        PixelPlayerRenderer.Draw(Constants.WorldToScreen(rush.Position), -Vector2.UnitY, "LB", color);
        DrawBlockCue(rush);
    }

    private static void DrawBlockCue(KickBlockRush rush)
    {
        var visual = Constants.WorldToScreen(rush.Position);
        GameplayHud.ControlRing(rush.Position, 14);
        string label = rush.InWindow ? "X: JUMP NOW" : "WAIT FOR THE KICK";
        int width = Raylib.MeasureText(label, 14) + 16;
        int x = (int)visual.X - width / 2, y = (int)visual.Y - 40;
        Raylib.DrawRectangle(x, y, width, 24, Palette.HudSurface);
        Raylib.DrawText(label, x + 8, y + 5, 14, rush.InWindow ? Palette.Gold : Palette.White);
    }
}
