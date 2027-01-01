using Kiln;
using Kiln.TestKit;
using KilnShaper.Client;
using KilnShaper.Protocol;
using KilnShaper.Tools;
using Xunit;

namespace KilnShaper.Tests;

/// <summary>1.16.2: a click with the wand or a brush where the player may not use Shaper says so, and the game keeps the click.</summary>
public sealed class DeniedClicksTests
{
    private const string NoAccess = "You can't use Kiln Shaper on this server. Ask an admin for access.";

    private sealed class Hands : IWandHeldSource
    {
        public bool Held { get; set; }
        public int BrushNumber { get; set; }
        public bool ReadsHand => true;
        public void Dispose() { }
    }

    private sealed class Transport : IShaperTransport
    {
        public bool CanSend => true;
        public void Hello(ShaperHello hello) { }
        public void Request(ShaperRequest request) { }
        public void Cancel(uint id) { }
    }

    private static void With(string name, Action<ShaperClient, Hands, BrushControllerTests.FakeInputs, List<string>, long[], bool[]> test)
    {
        using var kiln = new KilnHarness();
        kiln.Run(() =>
        {
            var hands = new Hands();
            var inputs = new BrushControllerTests.FakeInputs();
            var alerts = new List<string>();
            long[] now = [50_000];
            bool[] hud = [true];
            using var client = new ShaperClient(null!, new Transport(), Config.Register<ShaperClientSettings>(ConfigKind.Client, "denied-" + name))
            {
                Post = a => a(), Hints = new ShaperHintBoard(), Say = _ => { }, Alert = alerts.Add, Clock = () => now[0], HudVisible = () => hud[0],
            };
            client.StartHands(hands, inputs);
            test(client, hands, inputs, alerts, now, hud);
        });
    }

    private static bool Click(BrushControllerTests.FakeInputs inputs, uint button = ShaperInput.Left, bool down = true, bool repeat = false, bool captured = false) =>
        inputs.Listener!(new KeyPress(button, 0, KeyMods.None, down, repeat, captured, false));

    private static ShaperWelcome Denied(string text = NoAccess) => new(ShaperProtocol.Version, ShaperGrant.None with { Text = text }, .5);

    [Theory] [InlineData(true)] [InlineData(false)]
    public void A_click_without_access_says_why_and_stays_the_games(bool wand) => With(wand ? "wand" : "brush", (client, hands, inputs, alerts, now, _) =>
    {
        client.OnWelcome(Denied());
        client.TickHands();
        Assert.Equal(0, inputs.Listening); // nothing of Shaper's in the hand
        if (wand) hands.Held = true; else hands.BrushNumber = 1;
        client.TickHands();
        Assert.Empty(inputs.Begun); // takes nothing from the game
        Assert.False(Click(inputs));
        Assert.Equal([NoAccess], alerts);

        now[0] += DeniedClicks.GapMs - 1;
        Click(inputs, ShaperInput.Right);
        Assert.Single(alerts);
        now[0]++;
        Click(inputs, ShaperInput.Right);
        Assert.Equal(2, alerts.Count);

        hands.Held = false; hands.BrushNumber = 0;
        client.TickHands();
        Assert.Equal(0, inputs.Listening);
    });

    [Fact]
    public void Only_a_players_own_click_in_the_world_counts() => With("only", (client, hands, inputs, alerts, _, hud) =>
    {
        client.OnWelcome(Denied(""));
        hands.Held = true;
        client.TickHands();
        Click(inputs, down: false);
        Click(inputs, repeat: true);
        Click(inputs, captured: true);
        Click(inputs, ShaperInput.Z);
        hud[0] = false; // a game screen came up since the last tick
        Click(inputs);
        Assert.Empty(alerts);
        hud[0] = true;
        Click(inputs);
        Assert.Equal([NoAccess], alerts); // a server that gives no words
    });

    [Fact]
    public void With_access_or_off_a_Shaper_server_nothing_is_said() => With("access", (client, hands, inputs, alerts, _, _) =>
    {
        hands.Held = true;
        client.TickHands();
        Assert.Equal(0, inputs.Listening);
        client.OnWelcome(Denied());
        client.TickHands();
        Assert.Equal(1, inputs.Listening);
        client.OnWelcome(new(ShaperProtocol.Version, ShaperGrant.None with { CanUse = true, Tabs = ShaperTabs.Select }, .5)); // an admin gives access
        client.TickHands();
        Assert.Single(inputs.Sessions); // the wand works
        Assert.Equal(1, inputs.Listening); // its own wheel listener alone
        Assert.Empty(alerts);
    });
}
