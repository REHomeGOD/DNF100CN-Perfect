// FIX-0009 第147批。chn_battlepass.etc 的两条升级奖励线和满级奖励。
namespace FreshRoot;
internal static class PassItems
{
    internal const int Expansion=490710285, WatcherPass=490710281;
    internal static bool InventoryStep(long item) => NativeCouponsCN.Find(item)?.Page==1 || item is 2660298 or 10005280 or 490025819 or Expansion or
        10164965 or 490002123 or 490006980 or 490704516 or 490013842 or
        490016592 or 490700946 or 490707491 or 490709106 or 490709683 or 490709997 or 490710394;
    internal static bool NextCargo(long item) => NativeCouponsCN.Find(item)?.Page==2 || item is 10302218 or 490001934 or 490002122 or
        2660417 or 10008055 or 10093791 or 10099155 or 10147637 or 10318918 or 490024914 or 490710632;
    internal static bool NextSharedCargo(long item) => NativeCouponsCN.Find(item)?.Page==3 || item is 10318919 or 490024915 or 490710633;
    internal static bool ExpansionTool(long item) => InventoryStep(item) || NextCargo(item) || NextSharedCargo(item);
    internal static bool StreetOnly(long item) => NativeCouponsCN.Find(item)?.Street==true || item is 10164965 or 10302218 or 10099155 or 10147637 or 10318918;
    internal static bool NoRaid(long item) => NativeCouponsCN.Find(item)?.NoRaid==true || item is Expansion or 490024914 or 490024915 or
        490709683 or 490709997 or 490710394 or 490710632;
    internal static int CargoTool(long item) => item switch {490710286 or 10088432 or 10088648 or 10313705=>110,490710287=>68,_=>NativeCouponsCN.Find(item)?.Tool??0};
    internal static int CargoStage(long tool) => tool switch {110=>2,68=>4,_=>0};
    internal static bool MedalBox(long item) => item is 490710291 or 490710293 or 490710317;
    internal static bool Material(long item) => item is
        490700411 or 490704411 or 490704427 or 490706388 or 490706389 or 490710281 or 490710315 or 490710316;
    internal static int Limit(long item) => item switch
    {
        490700411 or 490710285 or 490710334 => 1,
        490703929 or 490703931 or 490710283 or 490710284 or 490710300 or 490710301 or 490710302 or
        490710335 or 490710349 or 490710356 or 490710359 or 490710362 => 1000,
        _ => 0
    };

    // Dedicated equipment, wardrobe, contract and jar actions must not be
    // substituted with deletion of one stack on ordinary use.
    internal static bool Dedicated(long item) => item is
        2660452 or 2660834 or 490703887 or 490704046 or 490704493 or 490705043 or 490705044 or
        490706390 or 490706394 or Expansion or >=490710295 and <=490710306 or 490710318 or
        >=490710320 and <=490710323 or 490710326 or 490710334 or 490710350 or 490710361 or 490710362;

    internal static bool OutfitJar(long item) => item is 490710326 or 490710334;
    internal static long DrawOutfitBox(long item, int ticket) => item switch
    {
        490710326 when ticket>=0 => ticket switch
        {
            < 3200 => 490710328,
            < 6400 => 490710329,
            < 9700 => 490710330,
            < 9800 => 490710331,
            < 9900 => 490710332,
            < 10000 => 490710333,
            _ => 0
        },
        490710334 when ticket>=0 => ticket switch
        {
            < 9700 => 490710339,
            < 10000 => 490710348,
            _ => 0
        },
        _ => 0
    };
}
