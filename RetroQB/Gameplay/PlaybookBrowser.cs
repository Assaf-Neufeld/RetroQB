using RetroQB.Entities;
using RetroQB.Routes;

namespace RetroQB.Gameplay;

public sealed record BrowserInput(bool Toggle = false, int Move = 0, int Page = 0, int Jump = 0,
    bool Family = false, bool Formation = false, bool Category = false, bool Concept = false,
    bool Favorites = false, bool Star = false, bool Select = false, bool Close = false, bool Flip = false, bool Reset = false,
    int Row = 0, bool Suggestion = false);

/// <summary>Browsing owns a separate preview. Only confirmation mutates the active call.</summary>
public sealed class PlaybookBrowser
{
    public const int PageSize = 12;
    public const int Columns = 4;
    private readonly PlayManager _plays;
    private readonly Dictionary<ResolvedPlay, FormationResult> _diagrams = new();
    private float _diagramLos = float.NaN;
    private OffensiveTeamAttributes? _diagramTeam;
    private int _cursor;
    internal static IReadOnlyList<AI.MatchAction> SpecialCalls { get; } =
        [AI.MatchAction.FieldGoal, AI.MatchAction.Punt, AI.MatchAction.Kneel];
    internal int? SpecialCursor { get; private set; }
    internal Func<AI.MatchAction, bool>? SpecialAvailable { get; set; }
    public OffensiveTeamAttributes Team { get; set; } = OffensiveTeamAttributes.Default;
    public PlaybookFavorites Favorites { get; }
    public bool IsOpen { get; private set; }
    public PlayType? Family { get; private set; }
    public string? Formation { get; private set; }
    public PlayCategory? Category { get; private set; }
    public string? Concept { get; private set; }
    public bool FavoritesOnly { get; private set; }
    public IReadOnlyList<PlayDefinition> Results { get; private set; } = [];
    public int Cursor => _cursor;
    public ResolvedPlay? Preview { get; private set; }
    public FormationResult? Actors { get; private set; }
    internal float LineOfScrimmage => _plays.LineOfScrimmage;
    internal ResolvedPlay SuggestedPlay => _plays.SuggestedPlay;
    internal ResolvedPlay At(int index) => index == Cursor ? Preview! : _plays.Resolved(Results[index].Id);

    internal FormationResult DiagramActors(ResolvedPlay play)
    {
        if (_diagramLos != LineOfScrimmage || _diagramTeam != Team)
        {
            _diagrams.Clear();
            _diagramLos = LineOfScrimmage;
            _diagramTeam = Team;
        }
        if (_diagrams.TryGetValue(play, out var cached)) return cached;
        var actors = new FormationFactory().CreateFormation(play, LineOfScrimmage, Team);
        RouteAssigner.AssignRoutes(actors.Receivers, play);
        _diagrams.Add(play, actors);
        return actors;
    }
    public string Filters => $"{Family?.ToString() ?? "All calls"} | {Category?.ToString() ?? "All categories"}\n"
        + $"{Formation ?? "All formations"}\n{Concept ?? "All concepts"}{(FavoritesOnly ? " | Favorites" : "")}";
    public PlaybookBrowser(PlayManager plays, PlaybookFavorites? favorites = null)
    {
        _plays = plays;
        Favorites = favorites ?? new(plays.Catalog);
    }
    public void Open()
    {
        _diagrams.Clear();
        SpecialCursor = null;
        IsOpen = true; Refresh();
        if (Results.Count == 0) { Family = null; Formation = null; Category = null; Concept = null; FavoritesOnly = false; Refresh(_plays.SelectedPlay.Id); }
    }
    public void Close() => IsOpen = false;
    public string? Update(BrowserInput input) => Update(input, out _);

    internal string? Update(BrowserInput input, out AI.MatchAction? action)
    {
        action = null;
        if (input.Toggle || input.Close) { if (IsOpen) Close(); else if (input.Toggle) Open(); return null; }
        if (!IsOpen) return null;
        var previous = Preview;
        string? keep = previous?.Id;
        if (input.Reset) { Family = null; Formation = null; Category = null; Concept = null; FavoritesOnly = false; }
        if (input.Family) Family = Family switch { null => PlayType.Pass, PlayType.Pass => PlayType.Run, _ => null };
        if (input.Formation) Formation = Next(_plays.Catalog.Plays.Select(p => p.Info.Formation).Distinct().Order().ToArray(), Formation);
        if (input.Category) Category = Next(Enum.GetValues<PlayCategory>(), Category);
        if (input.Concept) Concept = Next(_plays.Catalog.Plays.Select(p => p.Info.Concept).Distinct().Order().ToArray(), Concept);
        if (input.Favorites) FavoritesOnly = !FavoritesOnly;
        if (input.Star && keep != null) Favorites.Toggle(keep);
        if (input.Family || input.Formation || input.Category || input.Concept || input.Favorites || input.Star || input.Reset) Refresh(keep);
        if (previous != null && Preview?.Id == previous.Id && !ReferenceEquals(Preview, previous))
        { Preview = previous; BuildActors(); }
        if (input.Suggestion)
        {
            string suggestion = SuggestedPlay.Id;
            if (!Results.Any(play => play.Id == suggestion))
            {
                Family = null; Formation = null; Category = null; Concept = null; FavoritesOnly = false;
            }
            Refresh(suggestion);
        }
        if (SpecialAvailable != null)
        {
            int lastOnPage = Math.Min(Results.Count - 1, (_cursor / PageSize + 1) * PageSize - 1);
            if (SpecialCursor == null && input.Row > 0 && _cursor + Columns > lastOnPage)
            {
                SpecialCursor = Math.Min(_cursor % Columns, SpecialCalls.Count - 1);
                return null;
            }
            if (SpecialCursor is { } special)
            {
                if (input.Row < 0 || input.Page != 0 || input.Jump != 0 || input.Suggestion)
                {
                    SpecialCursor = null;
                    if (input.Row < 0) return null;
                }
                else
                {
                    SpecialCursor = Math.Clamp(special + input.Move, 0, SpecialCalls.Count - 1);
                    var call = SpecialCalls[SpecialCursor.Value];
                    if (input.Select && SpecialAvailable(call)) { action = call; Close(); }
                    return null;
                }
            }
        }
        if (Results.Count == 0) return null;
        int cursor = Math.Clamp(input.Jump != 0 ? input.Jump < 0 ? 0 : Results.Count - 1
            : _cursor + input.Move + input.Row * Columns + input.Page * PageSize, 0, Results.Count - 1);
        if (cursor != _cursor) { _cursor = cursor; BuildPreview(); }
        if (input.Flip) { Preview = Preview!.Flip(); BuildActors(); }
        if (!input.Select) return null;
        Close(); return Preview!.Id;
    }
    public void Refresh(string? keep = null)
    {
        SpecialCursor = null;
        var matches = _plays.Catalog.Plays.Where(p => (!Family.HasValue || p.Family == Family)
                && (Formation == null || p.Info.Formation == Formation) && (!Category.HasValue || p.Info.Category == Category)
                && (Concept == null || p.Info.Concept == Concept) && (!FavoritesOnly || Favorites.Contains(p.Id)))
            .OrderBy(p => p.Info.Formation, StringComparer.Ordinal)
            .ThenBy(p => p.Info.Concept, StringComparer.Ordinal).ThenBy(p => p.Id, StringComparer.Ordinal).ToArray();
        string suggested = SuggestedPlay.Id;
        var priority = new[] { suggested }.Concat(_plays.CallSheet.PassIds).Concat(_plays.CallSheet.RunIds)
            .Distinct().Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        var pass = FamilyQueue(PlayType.Pass);
        var run = FamilyQueue(PlayType.Run);
        var ordered = new List<PlayDefinition>(matches.Length);
        while (pass.Count > 0 || run.Count > 0)
        {
            TakePair(pass);
            TakePair(run);
        }
        Results = ordered;
        _cursor = Math.Max(0, Results.ToList().FindIndex(p => p.Id == keep)); BuildPreview();

        Queue<PlayDefinition> FamilyQueue(PlayType family) => new(matches.Where(play => play.Family == family)
            .OrderBy(play => priority.GetValueOrDefault(play.Id, int.MaxValue)));

        void TakePair(Queue<PlayDefinition> calls)
        {
            for (int i = 0; i < Columns / 2 && calls.TryDequeue(out var call); i++) ordered.Add(call);
        }
    }
    public void RebasePreview() { if (IsOpen) BuildActors(); }
    private void BuildPreview() { Preview = Results.Count == 0 ? null : _plays.Resolved(Results[_cursor].Id); BuildActors(); }
    private void BuildActors()
    {
        Actors = Preview == null ? null : DiagramActors(Preview);
    }
    private static string? Next(string[] options, string? value)
    { int index = Array.IndexOf(options, value); return index + 1 == options.Length ? null : options[index + 1]; }
    private static T? Next<T>(T[] options, T? value) where T : struct
    { int index = value.HasValue ? Array.IndexOf(options, value.Value) : -1; return index + 1 == options.Length ? null : options[index + 1]; }
}
