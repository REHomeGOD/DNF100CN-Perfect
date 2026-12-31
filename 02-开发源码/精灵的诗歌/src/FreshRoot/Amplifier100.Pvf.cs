// CN100 [portable amplify] with [check usable itemlevel]. The old level,
// including both endpoints, is checked before the attempt. Costs are unchanged.
namespace FreshRoot;
internal readonly record struct Amplifier100(int Low, int High, int From, int Through, int Delay)
{
    internal bool Available => High>0;
    internal bool Accepts(int level,int upgrade) => Available && level>=Low && level<=High &&
        upgrade>=From && upgrade<=Through;
    internal static Amplifier100 Get(long id) => id switch
    {
        10004748 => new(1,85,0,9,0),
        10151892 => new(1,90,0,30,0),
        10165012 => new(1,90,0,30,0),
        490013623 => new(55,95,0,6,0),
        490014379 => new(55,100,0,6,0),
        490016589 => new(1,100,0,30,0),
        490018252 or 490018253 => new(1,100,0,6,0),
        490020110 => new(1,100,0,6,0),
        490020771 => new(1,100,0,30,0),
        490021326 => new(1,100,0,30,0),
        490022558 => new(1,100,0,30,0),
        490022741 => new(1,100,0,30,0),
        490023466 => new(1,100,0,6,0),
        490023512 => new(1,100,0,30,0),
        490025667 => new(1,100,0,30,0),
        490025776 => new(1,100,0,30,0),
        490026228 => new(1,100,0,30,0),
        490026298 => new(1,100,0,30,0),
        490704577 => new(55,95,0,6,0),
        490704578 => new(55,95,7,30,0),
        490705782 => new(55,100,0,6,0),
        490705783 => new(55,100,7,30,0),
        490707012 => new(1,100,0,30,1000),
        490708084 => new(55,100,0,30,1000),
        490709068 => new(55,100,0,30,1000),
        490710152 => new(55,100,0,30,1000),
        490710162 => new(55,100,0,30,1000),
        490710165 => new(55,100,0,30,1000),
        490710299 => new(55,100,0,30,1000),
        490710877 => new(55,100,0,30,1000),
        490711027 => new(55,100,0,30,1000),
        _ => PortableCraftCN.Amplifier(id)
    };
}
