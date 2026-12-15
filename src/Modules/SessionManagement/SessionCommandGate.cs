namespace SessionManagement;

// Adoption and direct sends must not race between their checks and native side effects.
internal sealed class SessionCommandGate
{
    internal SemaphoreSlim Gate { get; } = new(1, 1);
}
