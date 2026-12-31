using System;
using System.Linq;

namespace FreshRoot;

// 协战师和蓝拳使者的上衣技能。客户端 skill/abilitydatas.dat 第 550、1450 组在原表末尾各多 23 项，
// 服务端各张装扮属性表都是按原版导出的，读表时统一补上。普通上衣（第 100550 组）没有这些选项。
internal static class CareerCoats
{
    private const int Gunner=5,Priest=14;
    private static readonly int[] Paramedic=Enumerable.Range(102,23).ToArray();
    private static readonly int[] Infighter=Enumerable.Range(85,23).ToArray();

    private static (int[] Added,int Last) For(int job)=>job switch
    {
        Gunner=>(Paramedic,101),
        Priest=>(Infighter,83),
        _=>([],-1)
    };

    // 只认整张上衣技能表：选项多，且含原表最后一项。
    private static int[] Extend(int job,int[] options)
    {
        var (added,last)=For(job);
        return added.Length==0 || options.Length<80 || !options.Contains(last) || options.Contains(added[^1])
            ? options : options.Union(added).ToArray();
    }

    internal static int[] Extend(string[] jobs,int[] options)=>jobs is ["at gunner"] ? Extend(Gunner,options)
        : jobs is ["at priest"] ? Extend(Priest,options) : options;

    internal static int[] ExtendMask(int jobs,int[] options)=>jobs switch
    {
        1<<Gunner=>Extend(Gunner,options),
        1<<Priest=>Extend(Priest,options),
        _=>options
    };

    internal static AvatarOptionRules.Rule Extend(AvatarOptionRules.Rule rule)
    {
        var options=Extend(rule.Jobs,rule.Options);
        return ReferenceEquals(options,rule.Options) ? rule : rule with {Options=options};
    }

    // 编译表不便改写时，用同一张表的末项代查。
    internal static int Native(int job,int option)
    {
        var (added,last)=For(job);
        return Array.IndexOf(added,option)>=0 ? last : option;
    }
}
