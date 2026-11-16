namespace RetroQB.Gameplay;

public enum PlayCategory { Quick, Crossers, Intermediate, Vertical, PlayAction, InsideRun, GapRun, EdgeRun, Draw, Surprise, Screen, MovingPocket }

/// <summary>Human-readable organization, independent of permanent IDs and hotkeys.</summary>
public sealed record PlaybookInfo(string Formation, string Concept, PlayCategory Category, string Description)
{
    public string CategoryLabel => Category switch
    {
        PlayCategory.PlayAction => "Play action", PlayCategory.InsideRun => "Inside run",
        PlayCategory.MovingPocket => "Moving pocket", PlayCategory.GapRun => "Gap run", PlayCategory.EdgeRun => "Edge run", _ => Category.ToString()
    };

    public static PlaybookInfo Legacy(string name, PlayType family, FormationDefinition formation, RunConcept run, bool wildcard) =>
        new(System.Text.RegularExpressions.Regex.Replace(formation.Type.ToString(), "(?<=[a-z])(?=[A-Z])", " ")
            .Replace("Base ", "").Replace("Pass ", "").Replace("Run ", ""), name,
            wildcard ? PlayCategory.Surprise : family == PlayType.Pass ? name switch
            {
                "Mesh" => PlayCategory.Crossers, "Bunch Quick" or "Slant Flat" => PlayCategory.Quick,
                "Four Verts" or "Deep Ins" or "Hail Mary" => PlayCategory.Vertical, "PA Deep" => PlayCategory.PlayAction,
                _ => PlayCategory.Intermediate
            } : RunCategory(run),
            wildcard ? "A generated combination; select again to reroll." : family == PlayType.Pass ? name switch
            {
                "Mesh" => "Read the shallow crossers under the clear-out.",
                "Bunch Quick" => "Use the bunch release to find a quick inside throw.",
                "Four Verts" => "Read the four vertical lanes and check down to the tight end.",
                "Deep Ins" => "Look for the deep inside break behind the linebackers.",
                "Hail Mary" => "Send all five receivers deep for a desperation throw.",
                "Combo" => "Read the dig and shallow cross; watch the RB turn upfield on the wheel.",
                "Flood" => "Work the sideline from the deep out to the flat.",
                "Smash" => "Read the corner above the outside hitch.",
                "Slant Flat" => "Read the flat defender and throw to the open level.",
                _ => "Read the coverage and work through the routes."
            } : "Follow the blocking toward the called gap.");

    public static PlayCategory RunCategory(RunConcept run) => run switch
    {
        RunConcept.Dive => PlayCategory.InsideRun, RunConcept.Power or RunConcept.Counter => PlayCategory.GapRun,
        RunConcept.Draw => PlayCategory.Draw, _ => PlayCategory.EdgeRun
    };
}
