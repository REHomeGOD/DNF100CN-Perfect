#nullable enable

namespace FreshRoot;

public sealed partial class CharStore
{
    // The creature template (including actual creature eggs) is type 26.
    // Pet equipment and food have no 5-byte N97 prefix.
    internal static bool MailCreature(long id) => id is >0 and <=uint.MaxValue &&
        !GiftCatalog.IsCreatureArtifact(id) && !GiftCatalog.IsCreatureConsumable(id) && GiftCatalog.IsCreature(id);

    internal static bool MailPetSlot(long id) => id is >0 and <=uint.MaxValue &&
        (GiftCatalog.IsCreatureArtifact(id) || GiftCatalog.IsCreatureConsumable(id) || MailCreature(id));
}
