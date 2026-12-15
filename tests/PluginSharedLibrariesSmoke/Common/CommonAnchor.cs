namespace Owned.Common;

public sealed class CommonAnchor
{
    public static Guid Identity { get; } = Guid.NewGuid();
    // Retain a genuine assembly reference: McMaster's default sharedTypes expansion sees
    // this unapproved library too; plugin-owned copies must nevertheless remain private.
    public static Type UnlistedType => typeof(Owned.Unlisted.UnlistedAnchor);
    // A genuine shared-framework reference, not a packaged foreign helper. Policy must
    // recognize its real framework asset provenance rather than require a private copy.
    public static Type FrameworkType => typeof(Microsoft.Extensions.Caching.Memory.MemoryCache);
}
