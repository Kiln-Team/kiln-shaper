using Kiln;
using KilnShaper.Client;
using KilnShaper.Panel;
using KilnShaper.Props;
using KilnShaper.Selections;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>What the Settings card changes, where else it can be changed, and that it is remembered.</summary>
public sealed class SettingsCardTests
{
    /// <summary>"Always show wall outlines" was on a page of the Props card and forgotten when the game closed.</summary>
    [Fact]
    public void Wall_outlines_are_one_switch_on_both_cards_and_are_remembered()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper"); // kiln-shaper-client.json, the mod's own
            var session = new PanelSessionTests.Session();
            using (var panel = new ShaperPanel(session))
            {
                panel.TickSidePanel();
                Assert.False(panel.WallOutlinesAlways);
                panel.SetWallOutlines(true); // the Settings card
                Assert.True(PropsClientModels.For(session).Tool.AlwaysShowWalls);
                panel.TickSidePanel(); panel.Tick();
                Assert.True(config.Value.AlwaysShowWallOutlines);
                PropsClientModels.For(session).Edit(t => t with { AlwaysShowWalls = false }); // the Props card
                Assert.False(panel.WallOutlinesAlways);
                panel.TickSidePanel(); panel.Tick();
                Assert.False(config.Value.AlwaysShowWallOutlines);
                panel.SetWallOutlines(true); panel.TickSidePanel(); panel.Tick();
            }
            // the next time the game starts
            var later = new PanelSessionTests.Session();
            using var next = new ShaperPanel(later);
            Assert.False(PropsClientModels.For(later).Tool.AlwaysShowWalls);
            next.TickSidePanel();
            Assert.True(PropsClientModels.For(later).Tool.AlwaysShowWalls);
        });
    }

    [Fact]
    public void One_row_puts_the_side_panel_away_or_at_either_edge()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            using var panel = new ShaperPanel(new PanelSessionTests.Session());
            panel.TickSidePanel();
            panel.ChooseSidePanel(0); panel.Tick();
            Assert.False(panel.SideChoices.On); Assert.False(config.Value.SidePanel);
            panel.ChooseSidePanel(1); panel.Tick();
            Assert.True(panel.SideChoices.On); Assert.Equal(SideDock.Left, panel.SideChoices.Dock);
            Assert.True(config.Value.SidePanel); Assert.True(config.Value.SidePanelLeft);
            panel.ChooseSidePanel(2); panel.Tick();
            Assert.Equal(SideDock.Right, panel.SideChoices.Dock); Assert.False(config.Value.SidePanelLeft);
        });
    }

    /// <summary>"Dock the side panel to the left" in Kiln's Mods menu was saved, and the panel stayed at the right
    /// until the game was started again.</summary>
    [Fact]
    public void A_setting_changed_in_Kilns_Mods_menu_counts_at_once()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            var session = new PanelSessionTests.Session();
            var panel = new ShaperPanel(session);
            panel.Start();
            panel.TickSidePanel();
            Assert.Equal((true, SideDock.Right, false), panel.SideChoices);
            Assert.True(panel.BrushHologramShown);

            void Menu(string key, bool value)
            {
                Assert.True(config.TrySet(key, value, out string error), error);
                panel.Tick(); panel.TickSidePanel();
            }
            Menu("sidePanelLeft", true);
            Assert.Equal((true, SideDock.Left, false), panel.SideChoices);
            Menu("sidePanelFolded", true);
            Assert.Equal((true, SideDock.Left, true), panel.SideChoices);
            Menu("sidePanel", false);
            Assert.False(panel.SideChoices.On);
            Menu("showBrushHologram", false);
            Assert.False(panel.BrushHologramShown);
            Menu("alwaysShowWallOutlines", true);
            Assert.True(panel.WallOutlinesAlways);
            Assert.True(config.Value.AlwaysShowWallOutlines); // taken, not switched back by the tick that saves the Props card's
            Menu("snapToFace", true);
            Assert.True(session.LineInFront);

            panel.Dispose();
            Assert.True(config.TrySet("sidePanelLeft", false, out _)); // the panel is gone: nobody listens
        });
    }

    [Fact]
    public void A_saved_pick_does_not_mask_a_menu_change_before_the_next_frame()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            using var client = new ShaperClient(null!, new ModeToolPickingTests.Transport(), config) { TickPost = a => a() };
            using var panel = new ShaperPanel(client);
            panel.PickHold(Preview.HoldBy.Middle);
            Assert.Equal("middle", config.Value.HoldBy);
            Assert.True(config.TrySet("holdBy", "corner", out string error), error);
            Assert.Equal(Preview.HoldBy.Corner, panel.HeldBy);
        });
    }

    /// <summary>"Hold it by" changed in the menu while a copy is set down: the lines and the preview Enter makes go to the new place together.</summary>
    [Fact]
    public void Hold_it_by_changed_in_Kilns_Mods_menu_builds_what_is_set_down_again()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            var session = new PanelSessionTests.Session { Copy = new(0, 0, 0, 7, 3, 4) };
            using var panel = new ShaperPanel(session) { WedgeLook = () => ShaperFace.South };
            panel.Start();
            panel.SetGrid(.5, default);
            Assert.True(panel.Choose("copy", "copy.paste"));
            panel.ArmedTool!.Primary(new(new(100, 5, 200), false, KeyMods.None, false));
            Assert.Equal("97,5,200", session.Sent[^1].Args.GetString("at"));
            session.HoldBy = KilnShaper.Preview.HoldBy.Corner; // the real session reads the file
            Assert.True(config.TrySet("holdBy", "corner", out string error), error);
            panel.Tick();
            Assert.Equal("100,5,200", session.Sent[^1].Args.GetString("at"));
        });
    }

    /// <summary>A change names what changed: another setting's pick that isn't in the file yet stays, and so does one made while
    /// Shaper's own save of the last pick is on its way.</summary>
    [Fact]
    public void A_change_elsewhere_leaves_the_players_newer_picks_alone()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            var config = Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            var saves = new Queue<Action>(); // Kiln's tick thread, one job at a time
            using var panel = new ShaperPanel(new PanelSessionTests.Session { Tick = saves.Enqueue });
            panel.Start();
            panel.TickSidePanel();

            panel.SetSideDock(SideDock.Left);
            Assert.True(config.TrySet("sidePanelFolded", true, out _)); // the menu, before Left is saved
            panel.Tick();
            Assert.Equal((true, SideDock.Left, true), panel.SideChoices);

            panel.SetSideDock(SideDock.Right); // again before the first save ran
            saves.Dequeue()();
            Assert.True(config.Value.SidePanelLeft);
            panel.Tick();
            Assert.Equal(SideDock.Right, panel.SideChoices.Dock);
            while (saves.TryDequeue(out var save)) save();
            panel.Tick();
            Assert.Equal(SideDock.Right, panel.SideChoices.Dock);
            Assert.False(config.Value.SidePanelLeft);
        });
    }

    /// <summary>At a large text size the left edge can't hold the panel beside the ring's tool list, and it sits at the right: the
    /// row says so, or the choice looks broken.</summary>
    [Fact]
    public void The_side_panel_row_says_when_the_chosen_edge_is_too_narrow()
    {
        using var kiln = new Kiln.TestKit.KilnHarness();
        kiln.Run(() =>
        {
            Config.Register<ShaperClientSettings>(ConfigKind.Client, "kiln-shaper");
            using var panel = new ShaperPanel(new PanelSessionTests.Session());
            panel.TickSidePanel();
            panel.ChooseSidePanel(1);
            string Note(float kilnSize)
            {
                var screen = new SidePanelEchoTests.KilnModel(2560, 1600, 200, kilnSize);
                panel.SideLayoutFor(screen.Input(1, panel.SideChoices.Dock, false, SideTab.Terrain, new(false, 0, false), true), screen.Measure);
                return panel.SettingNotes()[1];
            }
            string usual = Note(1);
            Assert.StartsWith("The common ground tools", usual);
            Assert.Equal("That edge has too little room for the panel on this screen, so it sits at the other one.", Note(1.1f));
            Assert.Equal(usual, Note(1));
            Note(1.1f);
            panel.ChooseSidePanel(2);
            Assert.Equal(usual, Note(1.1f));
        });
    }
}
