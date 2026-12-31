#nullable enable
namespace FreshRoot;

public sealed partial class GameServer
{
    // 单人时，掉到地上的同模板武器直接换成船锚。组队时保留原物，避免影响队友拾取。
    private long ImperialLoot(GameSession s, long item, long count) =>
        s.PartyId==0 || _parties.Members(s.PartyId).Count==1 ? ImperialKnight.Drop(s.Selected,item,count) : item;
}
