using Kiln;
using KilnShaper.Client;

namespace KilnShaper.Tools;

/// <summary>A player who may not use Shaper here clicks with the wand or a brush in hand: they are told why nothing happens (1.16.2).
/// Only listens: the game gets every click as always. Client main thread.</summary>
/// <param name="source">Where the clicks come from.</param>
/// <param name="denied">One of the two is in the hand on a Shaper server that doesn't let the player use Shaper.</param>
/// <param name="tell">Says why.</param>
/// <param name="post">Runs on the client main thread.</param>
/// <param name="clock">Milliseconds.</param>
internal sealed class DeniedClicks(IToolInputSource source, Func<bool> denied, Action tell, Action<Action> post, Func<long> clock) : IDisposable
{
    /// <summary>Said again at most this often, however often the player clicks.</summary>
    internal const long GapMs = 10_000;

    private IDisposable? listener;
    private long? toldAt;

    /// <summary>Each client tick.</summary>
    public void Tick()
    {
        if (!denied()) Stop();
        else listener ??= source.Listen(OnKey);
    }

    private bool OnKey(KeyPress k)
    {
        if (k.Down && !k.Repeat && !k.Captured && !k.TextInput && k.Code is ShaperInput.Left or ShaperInput.Right) post(Clicked);
        return false;
    }

    private void Clicked()
    {
        if (listener is null || !denied()) return;
        long now = clock();
        if (toldAt is { } at && now - at < GapMs) return;
        toldAt = now;
        tell();
    }

    private void Stop()
    {
        listener?.Dispose();
        listener = null;
        toldAt = null;
    }

    public void Dispose() => Stop();
}
