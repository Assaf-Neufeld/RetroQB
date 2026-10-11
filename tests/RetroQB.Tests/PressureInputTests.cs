using System.Numerics;
using System.Text.Json;
using Raylib_cs;
using RetroQB.Data;
using RetroQB.Development;
using RetroQB.Gameplay;
using RetroQB.Gameplay.Defense;
using RetroQB.Input;

namespace RetroQB.Tests;

public sealed class PressureInputTests
{
    [Theory]
    [InlineData(KeyboardKey.Q, true, false, 0, false)]
    [InlineData(KeyboardKey.W, false, true, 0, false)]
    [InlineData(KeyboardKey.E, false, false, 1, false)]
    [InlineData(KeyboardKey.R, false, false, 0, true)]
    [InlineData(KeyboardKey.H, false, false, 0, false)]
    [InlineData(KeyboardKey.J, false, false, 0, false)]
    [InlineData(KeyboardKey.X, false, false, 0, false)]
    public void DefensiveKeysHaveOneActionEach(KeyboardKey key, bool personnel, bool front, int pressure, bool flip)
    {
        var keyboard = new InputManager(pressed => pressed == key);
        Assert.Equal(personnel, keyboard.IsDefensivePersonnelPressed());
        Assert.Equal(front, keyboard.IsDefensiveFrontPressed());
        Assert.Equal(pressure, keyboard.GetDefensiveVariantStep());
        Assert.Equal(flip, keyboard.IsDefensiveFlipPressed());
        Assert.Equal(key == KeyboardKey.X, keyboard.IsFlipPlayPressed());
    }

    [Fact]
    public void ProductionKeyboardChangesShowSelectionAndReachTheSnappedPlan()
    {
        var keys = new HashSet<KeyboardKey>(); var keyboard = new InputManager(keys.Contains);
        var user = TeamCatalog.Get("ballers"); var cpu = TeamCatalog.Get("scarlet-guard");
        var session = new FullMatchSession(new ScriptedInput(), 101, new(user, cpu, cpu.Id));
        var drive = session.Drive; var qb = drive.Actors.Qb; var clock = session.Clock.Snapshot();
        double deadline = session.SnapRemaining;
        void Press(KeyboardKey key)
        {
            keys.Clear(); keys.Add(key);
            session.Update(0, new(Call: keyboard.GetDefensivePlaySelection(), Flip: keyboard.IsDefensiveFlipPressed(),
                DefensiveVariantStep: keyboard.GetDefensiveVariantStep(), DefensivePersonnel: keyboard.IsDefensivePersonnelPressed()));
        }
        Press(KeyboardKey.Q);
        Assert.Equal("Base", drive.PersonnelSelection);
        Assert.Contains("Q: Base (Base)", RetroQB.Rendering.FullMatchRenderer.SidebarControls(session, true));
        Press(KeyboardKey.Q);
        Assert.Equal(DefensePackage.Nickel, drive.CompiledPlan!.Package);
        Assert.Equal(DefenderSlot.OLB1, drive.Linebacker.Slot);
        Press(KeyboardKey.Nine); Press(KeyboardKey.E);
        Assert.Equal(PressureKind.Nickel, drive.CompiledPlan.Pressure.Selection.Kind);
        Press(KeyboardKey.R);
        Assert.Equal(FieldSide.Right, drive.CompiledPlan.Pressure.Selection.Side);
        Assert.Contains("Pressure: Nickel / Right", RetroQB.Rendering.FullMatchRenderer.SidebarControls(session, true));
        Assert.Same(qb, drive.Actors.Qb); Assert.Equal(clock, session.Clock.Snapshot());
        Assert.Equal(deadline, session.SnapRemaining);
        var plan = drive.CompiledPlan;
        session.Update(0, new(Ready: true));
        Assert.True(drive.Live); Assert.Same(plan, drive.Execution.DefenseRuntime!.Plan);
    }

    [Fact]
    public void UnavailablePressureControlsExplainWhyAndKeepThePlan()
    {
        var user = TeamCatalog.Get("ballers"); var cpu = TeamCatalog.Get("scarlet-guard");
        var session = new FullMatchSession(new ScriptedInput(), 101, new(user, cpu, cpu.Id));
        var drive = session.Drive;
        Assert.True(drive.SelectDefense("def.cover2-man")); var plan = drive.CompiledPlan;
        session.Update(0, new(DefensiveVariantStep: 1));
        Assert.Same(plan, drive.CompiledPlan);
        Assert.Contains("no other pressure variant", RetroQB.Rendering.FullMatchRenderer.SidebarControls(session, true));
        session.Update(0, new(Flip: true));
        Assert.Same(plan, drive.CompiledPlan);
        Assert.Contains("no pressure side", RetroQB.Rendering.FullMatchRenderer.SidebarControls(session, true));
        Assert.True(drive.SelectDefense("def.cover1")); Assert.Null(drive.SelectionRejection);
        Assert.True(drive.CycleFront()); plan = drive.CompiledPlan;
        session.Update(0, new(DefensiveVariantStep: -1));
        Assert.Same(plan, drive.CompiledPlan);
        Assert.Contains("Use W to select Even", RetroQB.Rendering.FullMatchRenderer.SidebarControls(session, true));
    }

    [Theory] [InlineData(KeyboardKey.Nine, 8)] [InlineData(KeyboardKey.Zero, 9)]
    public void RealKeyboardMappingSelectsPressureAndKeepsCpuActorsAndDeadline(KeyboardKey key, int index)
    {
        var pressed = new HashSet<KeyboardKey> { key }; var keyboard = new InputManager(pressed.Contains);
        var drive = new DefensiveDrive(new ScriptedInput(), 101, fixedCall: "pass.mesh", engine: DefensiveEngineMode.ZoneDevelopment);
        var session = new DefensivePlaySession(drive, 101); var actors = drive.Players.ToArray();
        double deadline = session.SnapRemaining; var clock = session.Clock.Snapshot(); var offense = drive.Plays.SelectedPlay;
        Assert.Equal(index, keyboard.GetDefensivePlaySelection());
        session.Update(0, new(Call: keyboard.GetDefensivePlaySelection()));
        Assert.Equal(index == 8 ? "def.edge" : "def.zero", drive.CompiledPlan!.Call.Id);
        Assert.Equal(actors, drive.Players); Assert.Same(offense, drive.Plays.SelectedPlay);
        Assert.Equal(clock, session.Clock.Snapshot()); Assert.Equal(deadline, session.SnapRemaining);
        string original = JsonSerializer.Serialize(drive.CompiledPlan, DefenseRedesignMatrix.Json);
        pressed.Clear(); pressed.Add(KeyboardKey.R);
        session.Update(0, new(Flip: keyboard.IsDefensiveFlipPressed()));
        Assert.NotEqual(original, JsonSerializer.Serialize(drive.CompiledPlan, DefenseRedesignMatrix.Json));
        session.Update(0, new(Flip: keyboard.IsDefensiveFlipPressed()));
        Assert.Equal(original, JsonSerializer.Serialize(drive.CompiledPlan, DefenseRedesignMatrix.Json));
        Assert.Equal(actors, drive.Players); Assert.Equal(deadline, session.SnapRemaining);
        var expected = drive.CompiledPlan;
        drive.Snap(); Assert.Same(expected, drive.Execution.DefenseRuntime!.Plan);
        var manual = drive.Linebacker;
        drive.Update(1f / 120);
        // Shared collision separation may displace an idle actor; it must not gain AI movement.
        Assert.Same(manual, drive.Linebacker); Assert.Equal(Vector2.Zero, manual.Velocity);
        Assert.False(drive.Execution.DefenseRuntime.Current!.Decisions.Single(i => i.Actor == manual.Slot).ActiveRusher);
        Assert.True(drive.Execution.DefenseRuntime.Current.Pressure!.ActualCount < expected.Pressure.Entries.Count);
    }

    [Fact]
    public void VariantKeysFilterUnavailableRosterAndInvalidChangeKeepsLastPlan()
    {
        var drive = new DefensiveDrive(new ScriptedInput(), 101, fixedCall: "pass.pistol-twins.scissors", engine: DefensiveEngineMode.ZoneDevelopment);
        var session = new DefensivePlaySession(drive, 101); session.Update(0, new(Call: 8));
        Assert.Equal(DefensePackage.Base, drive.CompiledPlan!.Package);
        var keys = new HashSet<KeyboardKey> { KeyboardKey.E }; var keyboard = new InputManager(keys.Contains);
        var before = drive.CompiledPlan; var actors = drive.Players.ToArray();
        Assert.False(drive.SelectPressure(new(PressureKind.Nickel))); Assert.Same(before, drive.CompiledPlan);
        Assert.NotNull(drive.SelectionRejection); Assert.Equal(actors, drive.Players);
        session.Update(0, new(VariantStep: keyboard.GetDefensiveVariantStep()));
        Assert.Equal(PressureKind.Mike, drive.CompiledPlan.Pressure.Selection.Kind);
        Assert.Null(drive.SelectionRejection);
        Assert.Contains(drive.CompiledPlan.Pressure.Entries, e => e.Actor == drive.CompiledPlan.ControlledActor);
        keys.Clear(); keys.Add(KeyboardKey.E);
        session.Update(0, new(VariantStep: keyboard.GetDefensiveVariantStep()));
        Assert.Equal(PressureKind.Edge, drive.CompiledPlan.Pressure.Selection.Kind);
        Assert.Equal(actors, drive.Players);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void FullMatchAndDefenseContextsPreserveClocksAndIgnoreSuspendedOrLiveChanges(bool fullMatch)
    {
        var input = new ScriptedInput(); var user = TeamCatalog.Get("ballers"); var cpu = TeamCatalog.Get("scarlet-guard");
        var full = new FullMatchSession(input, 101, new(user, cpu, cpu.Id), DefensiveEngineMode.ZoneDevelopment);
        var drive = fullMatch ? full.Drive : new DefensiveDrive(input, 101, fixedCall: "pass.mesh", engine: DefensiveEngineMode.ZoneDevelopment);
        var defense = new DefensivePlaySession(drive, 101);
        void Update(bool flip = false, int variant = 0, bool pause = false, bool focused = true, int? call = null)
        {
            if (fullMatch) full.Update(0, new(Call: call, Flip: flip, DefensiveVariantStep: variant, Pause: pause, Focused: focused));
            else defense.Update(0, new(Call: call, Flip: flip, VariantStep: variant, Pause: pause, Focused: focused));
        }
        Update(call: 8); var plan = drive.CompiledPlan!;
        double deadline = fullMatch ? full.SnapRemaining : defense.SnapRemaining;
        Update(pause: true); Update(flip: true, variant: 1, call: 9); Assert.Same(plan, drive.CompiledPlan);
        Update(pause: true); Update(flip: true, variant: 1, call: 9, focused: false); Assert.Same(plan, drive.CompiledPlan);
        Update(); Update(flip: true); Update(flip: true);
        Assert.Equal(JsonSerializer.Serialize(plan, DefenseRedesignMatrix.Json), JsonSerializer.Serialize(drive.CompiledPlan, DefenseRedesignMatrix.Json));
        Assert.Equal(deadline, fullMatch ? full.SnapRemaining : defense.SnapRemaining);
        drive.Snap(); plan = drive.CompiledPlan;
        Update(flip: true, variant: 1, call: 9); Assert.Same(plan, drive.CompiledPlan);
    }
}
