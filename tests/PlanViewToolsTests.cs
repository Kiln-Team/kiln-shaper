using System.Numerics;
using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.PlanView;
using KilnShaper.Protocol;
using KilnShaper.Props;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>The Props tool with Plan View's pointer.</summary>
public sealed partial class PlanViewTests
{
    [Fact]
    public void A_prop_placed_in_Plan_View_goes_where_the_pointer_is()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        rig.Feature.Register();
        var cell = new CellPos(6, 0, 4);
        rig.StepPick(PixelOf(rig, cell));
        rig.StepPick(PixelOf(rig, cell));
        using var model = new PropsClientModel(rig.Session, a => a());
        model.Target(new WorldPosition(50, 1, 50), Vector3.UnitY); // the character's crosshair
        model.Tool = model.Tool with { Template = new PropTemplate(Guid.NewGuid(), "Lamp", "Lamp", "Light") };
        var drafts = new List<PanelDraft>();
        var tool = new PropsPlacementTool(model, rig.Session, d => { drafts.Add(d); return true; });
        tool.Primary(new(cell, false, KeyMods.None, false));
        var sent = Assert.Single(drafts).Parameters!;
        double N(string key) => double.Parse(sent[key], System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(PlanViewClientFeature.TryPointed(rig.Session, out var on));
        Assert.Equal((on!.Value.Point.X, on.Value.Point.Y, on.Value.Point.Z), (N("x"), N("y"), N("z")));
        Assert.Equal((6, 4), ((int)Math.Floor(N("x") / .5), (int)Math.Floor(N("z") / .5)));

        rig.Feature.Exit();
        tool.Primary(new(cell, false, KeyMods.None, false));
        Assert.Equal("50", drafts[^1].Parameters!["x"]); // the crosshair again
    }

    [Fact]
    public void Shift_before_Q_in_Plan_View_thickens_a_floor_and_leaves_its_width_alone()
    {
        using var rig = new PlanTestRig();
        Assert.True(rig.Feature.Enter());
        using var panel = new ShaperPanel(rig.Session);
        panel.SetMaterials([new(9, "Stone Block", "Blocks", new(77), new(1, 2, 3, 4))]);
        panel.SetGrid(.5, default);
        panel.SetMaterial(9);
        Assert.True(panel.Choose("shapes", "shapes.masonry.RoundFloor"));
        rig.ArmedTool = panel.ArmedTool;
        var before = rig.ArmedTool!.InHand!.Value;
        var key = new KeyPress(ShaperInput.Q, 0, KeyMods.Shift, true, false, false, false);
        Assert.True(rig.Feature.OnHeldKey(key));
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x100, 0, KeyMods.Shift, true, false, false, true)));
        var after = rig.ArmedTool.InHand!.Value;
        Assert.Equal((before.Size, 2, 0), (after.Size, after.Thickness, after.Lift));
        rig.Feature.OnKeyInput(key with { Down = false });
        rig.Bindings.SetForTest(PlanViewBindingMap.Default.With(PlanViewAction.PanForward, "Shift+Q"));
        Assert.True(rig.Feature.OnHeldKey(key));
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x100, 0, KeyMods.Shift, true, false, false, true)));
        Assert.Equal(2, rig.ArmedTool.InHand!.Value.Thickness);
        Assert.NotEqual(before.Size, rig.ArmedTool.InHand!.Value.Size);
    }

    [Fact]
    public void Alt_wheel_in_Plan_View_turns_the_prop_and_doesnt_zoom()
    {
        using var rig = new PlanTestRig();
        Assert.True(rig.Feature.Enter());
        using var model = new PropsClientModel(rig.Session, a => a());
        model.Tool = model.Tool with { Template = new PropTemplate(Guid.NewGuid(), "Lamp", "Lamp", "Light") };
        rig.ArmedTool = new PropsPlacementTool(model, rig.Session, _ => true);
        double height = rig.Rig.Distance;
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x100, 0, KeyMods.Alt, true, false, false, true)));
        Assert.Equal(5, model.Tool.Yaw);
        Assert.True(rig.Feature.OnKeyInput(new KeyPress(0x101, 0, KeyMods.Shift | KeyMods.Alt, true, false, false, true)));
        Assert.Equal((4d, height), (model.Tool.Yaw, rig.Rig.Distance));
    }

    [Fact]
    public void Right_click_in_Plan_View_asks_about_the_pointer_s_spot()
    {
        using var rig = LaggyRig();
        rig.Session.DeferReplies = false;
        rig.Feature.Register();
        var cell = new CellPos(6, 0, 4);
        rig.StepPick(PixelOf(rig, cell));
        rig.StepPick(PixelOf(rig, cell));
        using var model = new PropsClientModel(rig.Session, a => a());
        model.Aimed = (new(50, 1, 50), 5); // from an earlier tick
        var tool = new PropsPlacementTool(model, rig.Session, _ => true);
        Assert.True(PlanViewClientFeature.TryPointed(rig.Session, out var on));
        Assert.True(tool.Secondary(new(cell, false, KeyMods.None, false)));
        var sent = rig.Session.Sent[^1].Args;
        Assert.Equal((on!.Value.Point.X, on.Value.Point.Z, false), (sent.GetDouble("x"), sent.GetDouble("z"), sent.GetBool(PropAim.OnObject)));

        rig.Feature.Exit();
        Assert.True(tool.Secondary(new(cell, false, KeyMods.None, false)));
        Assert.Equal(50, rig.Session.Sent[^1].Args.GetDouble("x")); // the crosshair again
    }

    [Fact]
    public void Plan_Views_point_follows_the_props_grid_surface_and_height()
    {
        var origin = new WorldPosition(0, 0, 0);
        var at = new WorldPosition(3.2, 1.1, 4.4);
        var tool = new PropsToolSettings(Height: 1);
        Assert.Equal(new WorldPosition(3.2, 2.1, 4.4), PropsClientRuntime.Pointed(tool, origin, .5, at, inAir: false));
        Assert.Equal(new WorldPosition(3, 2, 4.5), PropsClientRuntime.Pointed(tool with { Snap = PropSnap.Grid }, origin, .5, at, inAir: false));
        Assert.Equal(new WorldPosition(3.2, 2.1, 4.4), PropsClientRuntime.Pointed(tool with { Snap = PropSnap.Surface }, origin, .5, at, inAir: false));
        // nothing to stand on: it hangs at the pointer, as it hangs at the crosshair
        Assert.Equal(new WorldPosition(3.2, 2.1, 4.4), PropsClientRuntime.Pointed(tool with { Snap = PropSnap.Surface }, origin, .5, at, inAir: true));
    }
}
