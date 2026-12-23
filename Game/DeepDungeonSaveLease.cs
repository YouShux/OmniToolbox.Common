using System.Threading;

namespace OmniToolbox.Game;

public sealed class DeepDungeonSaveLease : IDisposable
{
    private static int Held;
    private bool disposed;

    public static bool IsHeld => Volatile.Read(ref Held) != 0;

    private DeepDungeonSaveLease() { }

    public static DeepDungeonSaveLease? TryAcquire() =>
        !IsHeld && Interlocked.CompareExchange(ref Held, 1, 0) == 0 ? new() : null;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Interlocked.Exchange(ref Held, 0);
    }
}
