"use strict";
// 控制台使用现有的角色快照和确认窗口。换页或换角色后丢弃未提交的选择。
window.mountGmPanel=function(ctx){
 const {panel,role,data:d,names,editor,review,by,esc,num,val,fmt,valid,field,choice,pair,btn,table,
        showInfo,chooseItem,preview,editWarning,questName,gradeNames,setReview}=ctx;
 const selected=panelNames.get(panel);
 if(!selected)throw Error("请重新进入 GM 控制台。");
 const text=(s)=>'<p class="gc-note">'+esc(s)+'</p>';
 const check=(id,s,v=false)=>'<label class="gc-check"><input type="checkbox" id="'+id+'"'+(v?' checked':'')+'>'+esc(s)+'</label>';
 const checked=id=>by(id)?.checked===true;
 const select=(id,title,list,value)=>choice(id,title,list,value);
 const range=(a,b,step=1)=>Array.from({length:Math.max(0,Math.floor((b-a)/step)+1)},(_,i)=>a+i*step);
 const nums=(start,end,suffix="",step=1)=>range(start,end,step).map(n=>[n,n+suffix]);
 const asNum=id=>Number(val(id));
 const selectedText=id=>by(id)?.selectedOptions[0]?.textContent||"";
 const on=(id,fn)=>{by(id).oninput=fn;};
 const label=id=>names[id]?.name||"物品";
 const itemName=id=>label(id)+" #"+id;
 const icon=(row)=>row?.icon?'<img class="gc-icon" src="'+esc(row.icon)+'" alt="">':"";
 const small=(t)=>'<small>'+esc(t)+'</small>';
 const link=(target,title)=>'<a class="gc-link" href="#'+target+'">'+esc(title)+'</a>';
 const info=(s)=>{review.hidden=false;review.innerHTML='<h3>'+esc(selected)+'</h3>'+text(s);};
 const tools=(...links)=>'<div class="gc-links">'+links.map(([id,s])=>link(id,s)).join("")+'</div>';
 const time=n=>n?new Date(+n*1000).toLocaleString("zh-CN",{hour12:false}):"—";
 const attr=["强化","增幅 · 力量","增幅 · 智力","增幅 · 体力","增幅 · 精神"].map((t,i)=>[i,t]);
 const rows=(list)=>list.length?'<div class="gc-list">'+list.join("")+'</div>':text("当前没有符合条件的记录。");
 const kv=(a,b,c="")=>'<div class="gc-row"><span>'+esc(a)+small(c)+'</span><b>'+esc(b)+'</b></div>';
 const title=s=>'<h3 class="gc-heading">'+esc(s)+'</h3>';
 const find=(id,s)=>'<input id="'+id+'" type="search" class="control" autocomplete="off" placeholder="'+esc(s)+'" aria-label="'+esc(s)+'">';
 let update=()=>{};
 setReview(()=>update());
 const propose=(cmd,action,details,note="",error="")=>{
   const invalid=editor.querySelector("input:invalid,select:invalid");
   const msg=error||(panel!=="rates"&&editWarning())||(invalid?"请检查填写的数值和范围。":"");
   preview({op:"gm-panel-edit",args:cmd,action,rows:[["操作",action],...details],info:note,warning:msg});
 };
 const body=()=>by("gcBody");
 function view(html,fn){
   body().innerHTML=html; update=fn||(()=>{}); update();
 }
 function sub(html,fn){
   by("gcSub").innerHTML=html;update=fn||(()=>{});update();
 }
 function split(html,fn,ids=["gcMode"]){
   view(html+'<div id="gcSub"></div>');
   for(const id of ids)on(id,fn);
   fn();
 }
 function mode(list,fn){
   split(select("gcMode","操作",list),()=>fn(val("gcMode")));
 }
 function readOnly(html){
   view(html);review.hidden=true;by("workspace").classList.add("gm-single");
 }
 function gridPager(items,length,key,draw){
   let at=0;
   const dest=by(key);
   function show(){
     const list=items(),last=Math.max(0,Math.ceil(list.length/length)-1);
     at=Math.min(last,at);
     dest.innerHTML=rows(list.slice(at*length,(at+1)*length).map(draw))+
       '<div class="gc-page"><button class="textlink" type="button" data-step="-1" '+(!at?"disabled":"")+'>上一页</button>'+
       '<span>'+fmt(list.length)+' 条 · '+(at+1)+' / '+(last+1)+'</span><button class="textlink" type="button" data-step="1" '+(at===last?"disabled":"")+'>下一页</button></div>';
     dest.querySelectorAll("[data-step]").forEach(b=>b.onclick=()=>{at+=Number(b.dataset.step);show();update();});
   }
   show();
   return ()=>{at=0;show();};
 }
 editor.innerHTML='<div class="gc-head"><h1>'+esc(selected)+'</h1>'+
     '<span>'+esc(panel==="rates"?"本机全服":role.name+" · Lv."+role.level)+'</span></div><div class="fields" id="gcBody"></div>';
 const careers=code=>(code%16?"分支 "+(code%16):"本职")+" · "+["未觉醒","一觉","二觉","三觉"][code>>4];
 function profile(){
   const professions=["未学习","附魔师","炼金术师","分解师","控偶师"];
   const contracts=[[22,"霸王契约"],[27,"达人契约"],[84,"成长契约"],[97,"晶之契约"]];
   const list=[["exp","累计经验"],["career","转职与觉醒"],["extras","开启特殊装备槽"],["sp","可用 SP"],["tp","TP 加成"],["reset","重置技能"],["expert","副职业"],["energy","恢复疲劳"],["contract","开通或续期契约"]];
   const header=tools(["money","金币与点券"],["grow","等级与疲劳"],["quest","一键任务"],["control/perks","网吧和黑钻"]);
   split(header+select("gcMode","调整项目",list),()=>{
     let a=val("gcMode"),caption=selectedText("gcMode");
     const submit=(data,values,note,error)=>propose({action:a,...data},caption,values,note,error);
     if(a==="exp")sub(field("gcExp","累计经验 · 满级 "+fmt(d.max),d.exp,0,d.max)+text("按本版经验表换算等级，调整不发升级奖励。"),
       ()=>submit({exp:num("gcExp")},[["当前经验",fmt(d.exp)],["目标经验",fmt(num("gcExp"))]],"",num("gcExp")===d.exp?"请填写新经验。":""));
     if(a==="career")sub(select("gcCareer","职业分支与觉醒阶段",d.careers.map(k=>[k,careers(k)]),d.career)+text("只显示本职业在该等级可用的阶段。新职业不兼容的装备、护石或任务会阻止转换。"),
       ()=>submit({value:asNum("gcCareer")},[["原职业",careers(d.career)],["目标",selectedText("gcCareer")]],"将按新职业重置技能与快捷栏，请确认职业分支。",!val("gcCareer")||asNum("gcCareer")===d.career?"请选择其他分支或阶段。":""));
     if(a==="extras")sub(rows([[1,"辅助装备"],[2,"魔法石"],[16,"耳环"]].map(([v,t])=>kv(t,d.extras&v?"已开":"未开"))),
       ()=>submit({},[["开启","辅助装备、魔法石、耳环"]],"只开启槽位，不发装备。",d.extras===19?"三个槽位都已开启。":""));
     if(a==="sp")sub(field("gcSp","保存后可用 SP",d.sp,0,50000-d.spent)+text("等级基础 "+fmt(d.baseSp)+"，已使用 "+fmt(d.spent)+"。已学技能保留，之后随等级增加。"),
       ()=>submit({value:num("gcSp")},[["可用 SP",fmt(d.sp)+" → "+fmt(num("gcSp"))]]));
     if(a==="tp")sub(field("gcTp","额外 TP",d.tpBonus,0,200)+text("当前可用 "+d.tp+" 点，角色 50 级起开放。"),
       ()=>submit({value:num("gcTp")},[["额外 TP",d.tpBonus+" → "+num("gcTp")]],"",role.level<50?"角色还未到 50 级。":""));
     if(a==="reset")sub(text("恢复当前分支的初始技能，保留副职业与装备。"),()=>submit({},[["已用 SP",fmt(d.spent)],["职业",careers(d.career)]],"技能等级和技能栏会重置。"));
     if(a==="energy")sub(text("今日剩余 "+d.fatigue+" / "+d.limit+"。"),()=>submit({},[["恢复至",d.limit]],"",d.limit===d.fatigue?"当前疲劳已满。":""));
     if(a==="expert")sub(pair(select("gcExpert","副职业",professions.map((t,i)=>[i,i?t:"清除副职业"]),d.expert),select("gcRank","级别",nums(1,d.maxRank," 级"),d.rank)),
       ()=>{const job=asNum("gcExpert");by("gcRank").disabled=!job;submit({job,rank:asNum("gcRank")},[["当前",professions[d.expert]+" "+d.rank],["修改为",job?professions[job]+" "+val("gcRank"):"清除"]],job===d.expert?"经验改到所选级别起点，保留配方。":"更换或清除职业将重置职业任务和配方，不扣金币。",!d.maxRank&&job?"20 级后开放副职业。":"");});
     if(a==="contract")sub(pair(select("gcContract","账号契约",contracts),field("gcDays","续期天数",7,1,3650))+
       rows(contracts.map(([id,name])=>kv(name,time(d.contracts[id])))),()=>submit({type:asNum("gcContract"),days:num("gcDays")},[["契约",selectedText("gcContract")],["增加",num("gcDays")+" 天"]],"账号共享，未到期的契约会顺延。"));
   });
 }
 function rates(){
   const factors=[["equipment","普通装备"],["world","世界掉落"],["epic","深渊史诗"],["mythic","神话装备"]];
   const factor=([k,n])=>field("gc"+k,n+" %",d[k],0,10000);
   view(check("gcEnabled","启用自定义规则",d.enabled)+pair(factor(factors[0]),factor(factors[1]))+
    pair(factor(factors[2]),factor(factors[3]))+field("gcFatigue","疲劳倍率 · 0 至 10",d.fatigue,0,10)+
    check("gcFree","免通用入场材料与攻坚门票",d.freeTickets)+check("gcMore","不限部分周常入场，奖励仍限次",d.unlimitedEntries)+
    text("掉率 100% 为本版原值，0 关闭对应随机掉落。史诗和神话作用于智慧、注视者等已接入路线，保底不变。疲劳为 0 时用完也能入场，恢复后沿用已用值。")+
    text("不限入场适用于启示之夜、黑鸦周常、流放者山脉和洞察之眼。保留任务、等级、专用材料和玩法条件。")+btn("gcOriginal","填回原规则"),
    ()=>{
      let o={action:"set",enabled:checked("gcEnabled"),fatigue:num("gcFatigue"),freeTickets:checked("gcFree"),unlimitedEntries:checked("gcMore")};
      for(const [k] of factors)o[k]=num("gc"+k);
      propose(o,o.enabled?"保存全服规则":"恢复原版规则",[["启用",o.enabled?"是":"否"],...factors.map(([k,n])=>[n,(o.enabled?o[k]:100)+"%"]),["疲劳倍率",o.enabled?o.fatigue:1],["免材料",o.enabled&&o.freeTickets?"是":"否"],["不限入场",o.enabled&&o.unlimitedEntries?"是":"否"]],"影响本机所有角色。掉落从下次开局生效。");
    });
   by("gcOriginal").onclick=()=>{for(const [k] of factors)by("gc"+k).value=100;by("gcFatigue").value=1;
     for(const k of ["gcEnabled","gcFree","gcMore"])by(k).checked=false;update();};
 }
 function perks(){
   const grades=["关闭","传说","史诗","普通"];
   view(rows([kv("网吧档位",grades[d.pcRoom]),kv("黑钻",d.blackDiamond?"已开启":"未开启"),kv("登录礼盒",d.loginClaimed?"已领取":"未领取"),kv("租赁礼盒",d.rentalClaimed?"已领取":"未领取")])+
     field("gcExtra","网吧额外每日疲劳",d.extraFatigue,0,156)+check("gcLogin","重置账号今日登录礼盒")+check("gcRental","重置当前角色租赁礼盒")+
     text("切换档位或黑钻请到启动器首页的特权设置。传说、史诗属性加成相同，登录礼盒不同，史诗另有租赁。优享礼遇是单独的合同。")+tools(["event","全服活动"],["control/role","账号契约"]),
     ()=>propose({action:"set",extraFatigue:num("gcExtra"),resetLogin:checked("gcLogin"),resetRental:checked("gcRental")},"保存网吧设置",
       [["额外疲劳",d.extraFatigue+" → "+num("gcExtra")],["重置登录",checked("gcLogin")?"是":"否"],["重置租赁",checked("gcRental")?"是":"否"]],"网吧开启时额外疲劳生效。重置额度不收回已领物品。"));
 }
function bag(){
    const cargo=panel==="cargo";
    const modes=cargo?[["deposit","存入物品"],["take","取出物品"],["expand","免费扩容"],["sort","整理仓库"],["gold","金币存取"]]:[["bag","背包物品"],["worn","已穿戴装备"],["medal","勋章卸下与删除"]];
    split((cargo?pair(select("gcBank","目的仓库",[[0,"个人仓库 · "+d.personal.length+"/"+d.size],[1,"账号金库 · "+d.shared.length+"/"+d.capacity]]),
       select("gcMode","操作",modes)):select("gcMode","查看范围",modes)),()=>{
       const op=val("gcMode"),shared=cargo&&!!asNum("gcBank"),size=shared?d.capacity:d.size,bank=shared?"账号金库":"个人仓库";
       const action=selectedText("gcMode");
       if(op==="medal"){
         const entries=d.medals||[],worn=x=>x.slot===65568,where=x=>worn(x)?"已穿戴 · 位置 32":"勋章栏 · 格 "+x.slot;
         if(!entries.length){
           sub(text("当前没有已穿戴或存放在勋章栏的勋章。"));
           info("勋章栏与普通背包分开管理，散装守护珠不在这里显示。");return;
         }
         sub(select("gcMedal","选择一枚勋章",entries.map((x,i)=>[i,where(x)+" · "+itemName(x.item)+" · +"+x.level+(x.hidden?" · 作品已停用":"")]))+
           '<div id="gcMedalAction"></div><div id="gcMedalConfirm"></div>');
         function chooseMedal(){
           const x=entries[asNum("gcMedal")],gems=x.gems.map(itemName).join("、")||"无";
           const actions=worn(x)?[["unequipMedal","卸下至勋章栏"]]:[["","请选择操作"]];
           by("gcMedalAction").innerHTML=select("gcMedalOp","操作",actions.concat([["deleteMedal","删除这枚勋章"]]))+
             text("强化 +"+x.level+" · 已镶嵌守护珠 "+gems);
           function chooseAction(){
             const action=val("gcMedalOp"),remove=action==="deleteMedal";
             by("gcMedalConfirm").innerHTML=remove?check("gcMedalDelete","确认删除所选勋章及其已镶嵌的守护珠"):"";
             update=()=>{
               if(!action){info("请核对物品和格位后再选择操作。");return;}
               const confirmed=remove&&checked("gcMedalDelete");
               propose({action,slot:x.slot,item:x.item,confirmed},remove?"删除这枚勋章":"卸下勋章",
                 [["来源",where(x)],["勋章",itemName(x.item)],["强化","+"+x.level],["守护珠",gems],
                  ...(!remove&&x.free>=0?[["移入","勋章栏 · 格 "+x.free]]:[])],
                 (remove?"只删除选中的一枚和它的镶嵌物。":"保留强化等级和镶嵌孔位。")+"有关格位无后续改动时可用快照撤销。",
                 x.blocked?"勋章有保护或格位冲突，无法操作。":!remove&&x.free<0?"勋章栏已满或格位冲突，不能卸下。":
                 remove&&!confirmed?"请核对格位并勾选删除确认。":"");
             };
             update();
           }
           on("gcMedalOp",chooseAction);chooseAction();
         }
         on("gcMedal",chooseMedal);chooseMedal();return;
       }

       if(op==="expand"){
         const list=(shared?[1,...range(8,240,8)]:range(8,264,16)).filter(n=>n>size);
         if(!list.length){sub(text("已扩至本版上限。"));info("当前容量 "+size+" 格。");return;}
         sub(select("gcExpand","目标容量",list.map(n=>[n,n+" 格"])),()=>propose({action:"expand",shared,size:asNum("gcExpand")},action,[[bank,size+" → "+val("gcExpand")+" 格"]],"扩容不消耗金币和材料，无法缩小。"));return;
       }
       if(op==="sort"){sub(text("按物品编号整理，保护已锁定格位，随装备迁移属性。"),()=>propose({action:"sort",shared},action,[["范围",bank],["数量",(shared?d.shared:d.personal).length+" 件"]]));return;}
       if(op==="gold"){
         if(!shared){sub(text("请把目的仓库切换为账号金库。"));info("个人仓库只存物品。");return;}
         sub(pair(select("gcDir","存取方向",[[1,"钱包 → 金库"],[0,"金库 → 钱包"]]),field("gcGold","金币数量",1))+
           text("钱包 "+fmt(d.gold)+" · 金库 "+fmt(d.saved)),()=>{
             const deposit=!!asNum("gcDir"),count=num("gcGold"),delta=deposit?count:-count;
             propose({action:"gold",shared,deposit,count},"确认存取",[["转移",fmt(count)],["钱包",fmt(d.gold-delta)],["账号金库",fmt(d.saved+delta)]],"按同一笔记录存取，金币总量不变。",!size?"请先开通金库。":!valid(d.gold-delta,0)||!valid(d.saved+delta,0)?"余额不足或超出上限。":"");
           });return;
       }
       const from=op==="take"?(shared?d.shared:d.personal):op==="worn"?d.worn:d.bag;
       let target=null;
       sub(pair(find("gcFind","名称、编号或格位"),select("gcLayout","显示",[[0,"列表"],[1,"网格"]]))+
         '<div id="gcItems"></div><div id="gcCount"></div>'+tools(["control/affix","调整装备词条"],["control/closet","装扮栏"],["control/jade","未央栏"]),()=>{
           if(op==="worn"){info("勋章可在上方切换到「勋章卸下与删除」单独处理。其他部位调整请前往词条自定义。");return;}
           if(!target){info(cargo?"点击物品，核对方向和数量。":"点选背包物品并核对格位。已锁定、融合和租赁装备不可删除。");return;}
           const x=target,n=num("gcQty");
           propose({action:cargo?"move":"delete",slot:x.slot,item:x.item,count:n,shared,deposit:op==="deposit"},cargo?action:"删除背包物品",
             [["来源",op==="take"?bank:"背包"],["格位",x.slot],["物品",itemName(x.item)],["数量",fmt(n)],...(cargo?[["移入",op==="deposit"?bank:"背包"]]:[])],
             cargo?"按游戏的绑定与空间限制转移。":"删除后无法撤销。请核对名称、数量和格位。",
             x.protect||(!cargo&&!x.canDelete)?"该格位不能这样操作。":cargo&&size===0?"请先扩容开通金库。":"");
         });
       const draw=gridPager(()=>from.filter(x=>(itemName(x.item)+" "+x.slot).toLowerCase().includes(val("gcFind").trim().toLowerCase())),16,"gcItems",
         x=>'<button type="button" data-slot="'+x.slot+'" class="gc-row" aria-pressed="'+(target===x)+'">'+icon(names[x.item])+'<span>'+esc(label(x.item))+
          small("格 "+x.slot+" · #"+x.item+(x.level?" · +"+x.level:""))+'</span><b>'+(x.protect?"锁定":op==="worn"?"穿戴":"× "+fmt(x.count))+'</b></button>');
       by("gcItems").addEventListener("click",ev=>{
         const b=ev.target.closest("[data-slot]");if(!b||op==="worn")return;
         target=from.find(x=>x.slot===Number(b.dataset.slot));
         by("gcItems").querySelectorAll("[data-slot]").forEach(v=>v.setAttribute("aria-pressed",v===b));
         by("gcCount").innerHTML=field("gcQty","格 "+target.slot+" · "+esc(itemName(target.item))+" · 数量",1,1,Math.min(2147483647,target.count));
         update();
       });
       on("gcFind",()=>{target=null;by("gcCount").replaceChildren();draw();});
       on("gcLayout",()=>by("gcItems").classList.toggle("gc-grid",asNum("gcLayout")===1));
    },cargo?["gcBank","gcMode"]:["gcMode"]);
 }
 function affix(){
    if(!d.gear.length){readOnly(text("请先准备可编辑的装备，租赁、临时和已锁定物品不列入。")+tools(["control/send","发放装备"]));return;}
    split(select("gcEquip","选择装备",d.gear.map((x,i)=>[i,(x.slot>=65536?"穿戴 "+(x.slot-65536):"背包 "+x.slot)+" · "+itemName(x.item)])),()=>{
      const x=d.gear[asNum("gcEquip")],pick={item:x.item,slot:x.slot};
      const options=[["enhance",x.remodel?"智慧改造":"强化、增幅与锻造"]];
      if(x.choices.length)options.push(["ability",x.remodel?"黑鸦改造遴选":"黑鸦圣者遴选"]);
      if(x.myth.length)options.push(["myth","神话词条"]);
      if(x.canLink||[1,3].includes(x.link))options.push(["echo","希洛克残香"]);
      if(x.ozma||x.link===4)options.push(["ozma","奥兹玛融合词条"]);
      sub('<div class="gc-row">'+icon(names[x.item])+'<span>'+esc(itemName(x.item))+small("等级 +"+x.level+" · 锻造 "+x.forge)+'</span></div>'+
        select("gcMode","属性类型",options)+'<div id="gcDetail"></div>');
      function redraw(){
        let a=val("gcMode"),out=by("gcDetail");
        const commit=(extra,details,tip="")=>propose({...pick,action:a,...extra},"保存"+selectedText("gcMode"),[["目标",selectedText("gcEquip")],...details],tip);
        if(a==="enhance"){
          out.innerHTML=field("gcUpgrade",x.remodel?"改造阶段":"强化或增幅等级",x.level,0,x.remodel?49:31)+
             (x.remodel?"":select("gcAmp","属性",attr,x.attribute)+(x.weapon?field("gcForge","锻造",x.forge,0,8):""));
          update=()=>commit({level:num("gcUpgrade"),type:x.remodel?0:asNum("gcAmp"),forge:x.weapon&&!x.remodel?num("gcForge"):0},
           [[x.remodel?"改造阶段":selectedText("gcAmp"),x.level+" → "+num("gcUpgrade")],["锻造",by("gcForge")?num("gcForge"):"不适用"]]);
        }else if(a==="ability"){
          out.innerHTML=select("gcLine","本版词条编号",[[0,"移除遴选"],...x.choices.map(o=>[o.id,"#"+o.id+(o.best?" · 同类最高 #"+o.best:" · 最高档")])],x.ability)+btn("gcTop","升至同类最高档");
          by("gcTop").onclick=()=>{const v=x.choices.find(o=>o.id===asNum("gcLine"));if(v?.best)by("gcLine").value=v.best;update();};
          update=()=>commit({value:asNum("gcLine")},[["遴选",x.ability+" → "+selectedText("gcLine")]]);
        }else if(a==="myth"){
          out.innerHTML=x.myth.map((opts,i)=>select("gcMyth"+i,"词条 "+(i+1),opts.map(k=>[k,"档位 "+k]),x.values[i])).join("")+btn("gcTop","选各行最高编号");
          by("gcTop").onclick=()=>{x.myth.forEach((o,i)=>by("gcMyth"+i).value=Math.max(...o));update();};
          update=()=>{const rolls=x.myth.map((_,i)=>asNum("gcMyth"+i));commit({rolls},[["原编号",x.values.slice(0,rolls.length).join(" / ")||"未生成"],["新编号",rolls.join(" / ")]],"实际词条效果按客户端显示。");};
        }else if(a==="ozma"){
          out.innerHTML=select("gcTier","随机词条档位",nums(1,3," 档"),(x.link===4?x.options:x.values)[0]||1);
          update=()=>commit({tier:asNum("gcTier")},[["目标档位",selectedText("gcTier")]],"已融合装备会同步修改拆分后材料的词条。");
        }else{
          const mats=[[10316033,"无形残香"],[10319954,"协同残香"]].filter(([m])=>!x.material||m===x.material);
          out.innerHTML=select("gcMat","融合材料",mats,x.material)+pair(...[0,1].map(i=>select("gcEcho"+i,"第 "+(i+1)+" 行",nums(1,18," 号"),x.options[i])))+btn("gcTop","两行调至同类最高档");
          by("gcTop").onclick=()=>{for(let i=0;i<2;i++){let n=asNum("gcEcho"+i);by("gcEcho"+i).value=asNum("gcMat")===10316033?Math.ceil(n/3)*3:13+(n-1)%6;}update();};
          update=()=>commit({material:asNum("gcMat"),first:asNum("gcEcho0"),second:asNum("gcEcho1")},[["材料",selectedText("gcMat")],["双词条",val("gcEcho0")+" / "+val("gcEcho1")]],x.material?"保留融合材料。":"GM 将直接添加融合，不扣除材料。");
        }
        update();
      }
      on("gcMode",redraw);redraw();
    },["gcEquip"]);
 }
 function gift(){
   const outfit=panel==="closet",picked=[];
   const parts=["帽子","头发","脸部","上衣","下装","鞋子","胸部","腰部","皮肤","光环","武器","光环皮肤"];
   const part=n=>parts[n===24?11:n]||("部位 "+n);
   let query="";
   view((outfit?title("当前穿戴")+rows(d.worn.map(x=>kv(part(x.slot),itemName(x.itemId))))+
      text("装扮栏剩余 "+d.room+" 格。下方用于组合发放清单，不改变当前穿戴。"):"")+
      '<div class="gc-tools">'+btn("gcPick",outfit?"选择装扮":"选择物品")+btn("gcClear","清空清单")+'</div>'+
      '<div id="gcGifts"></div>'+(outfit?select("gcDirect","发放方式",[[1,"装扮栏"],[0,"游戏邮箱"]]):text("最多九封邮件，每件装备一封。道具按填写数量发出，实际领取受游戏叠加和空间限制。")),()=>{
         const items=picked.map(({item,hash},i)=>({itemId:item.id,count:outfit?1:num("cQty"+i),level:by("cLv"+i)?num("cLv"+i):0,
          attribute:by("cType"+i)?asNum("cType"+i):0,forge:by("cForge"+i)?num("cForge"+i):0,name:item.name,path:item.path,hash}));
         const total=picked.reduce((n,e,i)=>n+(e.item.kind==="道具"?1:items[i].count),0);
         const direct=outfit&&!!asNum("gcDirect");
         propose({action:"deliver",items,direct},direct?"发到装扮栏":"寄送物品",
          items.map(i=>[i.name+" #"+i.itemId,"× "+i.count+(i.level||i.attribute?" · "+attr[i.attribute][1]+" +"+i.level:"")+(i.forge?" · 锻 "+i.forge:"")]),
          "发放后不能通过快照撤销。",!items.length?"请先选择物品。":total>9?"每批最多 9 封邮件。":"");
      });
   function refresh(){
     by("gcGifts").innerHTML=picked.map(({item:x},i)=>'<section class="gc-piece"><div class="gc-row">'+icon(x)+'<span>'+esc(x.name)+small(x.kind+" · #"+x.id)+'</span><button type="button" data-remove="'+i+'" class="textlink">移除</button></div>'+
       (outfit?"":x.kind==="装备"?pair(field("cQty"+i,"件数",1,1,9),field("cLv"+i,"强化 / 增幅 / 改造",0,0,31))+
       pair(select("cType"+i,"属性",attr),field("cForge"+i,"锻造 · 仅武器",0,0,8)):field("cQty"+i,"数量",1,1,x.kind==="道具"?1000000:1))+'</section>').join("");
     picked.forEach((p,i)=>{for(const [k,v] of Object.entries(p.fields||{}))if(by(k+i))by(k+i).value=v;});
     by("gcPick").disabled=picked.length>=9;update();
   }
   function save(){picked.forEach((p,i)=>{p.fields=Object.fromEntries(["cQty","cLv","cType","cForge"].filter(k=>by(k+i)).map(k=>[k,val(k+i)]));});}
   by("gcGifts").onclick=e=>{const b=e.target.closest("[data-remove]");if(!b)return;save();picked.splice(Number(b.dataset.remove),1);refresh();};
   by("gcPick").onclick=()=>chooseItem((item,hash,str)=>{query=str;save();picked.push({item,hash});refresh();},query);
   by("gcClear").onclick=()=>{picked.length=0;refresh();};refresh();
 }
function jade(){
    const namesCN="附加伤害增幅 暗附加伤害增幅 光附加伤害增幅 火附加伤害增幅 冰附加伤害增幅 技能攻击力增幅 暴击伤害增幅 伤害增幅 所有攻击力增幅 物攻魔攻增幅 装备攻击力增幅 全属强增幅 增益属性 增益属性比例 增益攻击力 增益攻击力比例 觉醒增益属性 觉醒增益比例 HP上限 MP上限 物理防御 魔法防御 物理暴击 魔法暴击 暗抗 光抗 火抗 冰抗 速度 回避 命中 暗属性 光属性 火属性 冰属性 10至15级技能 20至25级技能 30至35级技能 40至45级技能 55至60级技能 65至70级技能 75至80级技能 一觉技能 二觉技能 负重 跳跃力 HP恢复 MP恢复".split(" ");
    const terms=Object.fromEntries(d.real.map((o,i)=>[o.name,namesCN[i]]));
    const status="bleeding blind burn confuse curse freeze hold lightning poison sleep slow stone stun counter back_attack beast devil human organic spirit undead oddpower".split(" ");
    const cn="出血 失明 灼伤 混乱 诅咒 冰冻 束缚 感电 中毒 睡眠 减速 石化 眩晕 破招 背击 野兽 恶魔 人型 有机体 精灵 不死族 玉荣力".split(" ");
    status.forEach((k,i)=>{terms["add damage by "+k.replace("_"," ")]=cn[i]+"增伤";terms["add "+k+" resist"]=cn[i]+"抗性";terms["add "+k]="附加"+cn[i];terms["decrease "+k]="降低"+cn[i];});
    Object.assign(terms,{"super armor":"霸体","hold immune":"束缚免疫","dual hpmax physicaldefence":"HP 上限和物防","dual hpmax magicaldefence":"HP 上限和魔防","skill attack bonus":"技能攻击力","increase critical damage":"暴击伤害","increase damage":"伤害","all attack bonus":"所有攻击力","physical_magical attack":"物攻魔攻","equipment attack":"装备攻击力"});
    const colours={virtual_red:"红",virtual_blue:"蓝",virtual_green:"绿"};
    const tier=()=>select("gcFloor","来源阶",nums(1,18," 阶"),1);
    split(pair(select("gcMode","种类",[["ticket","司南"],["real","辟邪玉"],["other","玉荣"]]),tier()),()=>{
       const kind=val("gcMode"),ticket=kind==="ticket",floor=asNum("gcFloor");
       const list=ticket?d.tickets.filter(x=>x.floor===floor):d.jades.filter(x=>x.real===(kind==="real"));
       const name=x=>ticket?(x.party?"组队":"单人")+(x.special?" · 特殊":"")+(x.damaged?" · 破损":"")+(x.trade?" · 可交易":"")+" · "+itemName(x.itemId):x.name+" · "+itemName(x.itemId);
       if(!list.length){sub(text("该阶暂时没有可发放的票型。"));info("请切换来源阶。");return;}
       sub(select("gcJade","物品",list.map(x=>[x.itemId,name(x)]))+'<div id="gcRoll"></div>'+
         pair(select("gcDirect","发放方式",[[0,"发到邮箱"],[1,"放入专用栏"]]),field("gcQty","发放数量",1,1,9))+
         text("每份独立生成，专用栏已满时整批退回。当前未央物品共 "+d.owned.length+" 件。"));
       function draw(){
          const item=asNum("gcJade"),x=list.find(v=>v.itemId===item);
          by("gcRoll").innerHTML=ticket?text("司南各项附加属性按原表随机生成。"):
            pair(select("gcGen","词条方式",[[0,"按来源阶随机"],[1,"指定词条"]]),select("gcSeal","封装",x.seal?[[1,"初始封装"],[0,"不封装"]]:[[0,"不可封装"]]))+'<div id="gcLines"></div>';
          function options(){
            let custom=!ticket&&asNum("gcGen")===1;
            const pools=Array.from({length:ticket?0:x.rank},(_,i)=>x.real?d.real:d.other.filter(v=>v.mount===x.mounts[Math.min(i,x.mounts.length-1)]));
            if(!ticket)by("gcLines").innerHTML=custom?pools.map((pool,i)=>pair(
              select("gcId"+i,(colours[pool[0]?.mount]||"词条")+" "+(i+1),pool.map(o=>[o.id,"#"+o.id+" "+(terms[o.name]||o.name)]),pool[i%pool.length]?.id),
              '<div id="gcSlot'+i+'"></div>')).join("")+btn("gcMax","全部取上限")+text("输入整数档位，百分比效果以游戏显示为准。"):"";
            if(custom){
               function limits(i){
                 const o=pools[i].find(v=>v.id===asNum("gcId"+i));
                 by("gcSlot"+i).innerHTML=field("gcN"+i,o.minimum+" 至 "+o.maximum,o.maximum,o.minimum,o.maximum);
               }
               pools.forEach((_,i)=>{limits(i);on("gcId"+i,()=>limits(i));});
               by("gcMax").onclick=()=>{pools.forEach((_,i)=>limits(i));update();};
            }
            update=()=>{
               let args={action:"deliver",item,floor,quantity:num("gcQty"),direct:!!asNum("gcDirect"),seal:!ticket&&!!asNum("gcSeal")};
               if(custom)args.lines=pools.map((_,i)=>({id:asNum("gcId"+i),value:num("gcN"+i)}));
               propose(args,"发放"+selectedText("gcMode"),[["物品",selectedText("gcJade")],["阶数",floor],["词条",custom?args.lines.map(l=>"#"+l.id+" × "+l.value).join("，"):"随机"],
                 ...(!ticket?[["封装",selectedText("gcSeal")]]:[]),["去向",selectedText("gcDirect")],["数量",args.quantity]],"发放后不能通过快照撤销。");
            };
            update();
          }
          if(!ticket)on("gcGen",options);
          options();
       }
       on("gcJade",draw);draw();
    },["gcMode","gcFloor"]);
 }
 function post(){
    const chosen=new Set();
    const pending=d.messages.filter(m=>m.pending).length;
    view(text("最近 "+d.messages.length+" 封 · 待领 "+pending+" 封。收藏和待领附件不可删除。")+
         pair(select("gcFilter","状态",[["all","全部"],["open","待领取"],["done","无待领附件"]]),find("gcFind","邮件标题、编号、物品"))+
         '<div id="gcPosts"></div>',()=>{
       propose({action:"delete",ids:[...chosen]},"删除邮件",[["已选",chosen.size+" 封"],["邮件编号",[...chosen].join("、")||"—"]],"删除后不可恢复。",chosen.size?"":"请选择无待领附件的邮件。");
    });
    function describe(m){
      return [...m.items.map(x=>itemName(x.itemId)+" × "+fmt(x.count)),...(m.gold?["金币 "+fmt(m.gold)]:[]),...(m.cera?["点券 "+fmt(m.cera)]:[])].join("，");
    }
    const draw=gridPager(()=>d.messages.filter(m=>(val("gcFilter")==="all"||m.pending===(val("gcFilter")==="open"))&&
        (m.id+m.title+m.sender+describe(m)).includes(val("gcFind").trim())),8,"gcPosts",m=>
       '<label class="gc-row"><input type="checkbox" data-mail="'+esc(m.id)+'" '+(m.pending||m.saved?" disabled":"")+(chosen.has(m.id)?" checked":"")+'><span>'+
       esc(m.title||"无标题")+small("#"+m.id+" · "+m.sender+" · "+time(m.createdAt))+small(describe(m))+'</span><b>'+(m.saved?"收藏":m.pending?"待领":"可删")+'</b></label>');
    by("gcPosts").addEventListener("input",e=>{const id=e.target.dataset.mail;if(id)(e.target.checked?chosen.add(id):chosen.delete(id));});
    for(const k of ["gcFilter","gcFind"])on(k,()=>{chosen.clear();draw();});
 }
 function jobs(){
    const ids=new Set(),state=["未接取","进行中","已完成"];
    const kinds=Array.from(new Set(d.list.map(x=>x.grade))).sort();
    view(tools(["quest","等级范围完成与单项取消"])+find("gcFind","任务名、编号或前置")+
      pair(select("gcStatus","进度",[[3,"可管理"],[1,"进行中 / 可交付"],[0,"未接取"],[2,"已完成"],[4,"全部"]]),
           select("gcGrade","类型",[["","全部类型"],...kinds.map(g=>[g,gradeNames[g]||g])]))+
      select("gcCommand","批量操作",[["accept","批量接取"],["ready","标记可交付"],["complete","无奖励完成"]])+
      '<div class="gc-tools">'+btn("gcPage","选本页可操作项")+btn("gcNone","清空选择")+'</div><div id="gcJobs"></div>',()=>{
        const a=val("gcCommand");
        propose({action:a,ids:[...ids]},selectedText("gcCommand"),[["任务数",ids.size],["任务编号",[...ids].join("、")||"—"]],
          a==="complete"?"不发放任何任务奖励。":"服务端会重查前置、角色和互斥任务。需要实物或专用流程的任务保留原条件。",ids.size>64?"每批最多 64 项。":ids.size?"":"请选择任务。");
      });
    const filter=()=>d.list.filter(q=>{const s=asNum("gcStatus");return (s===4||s===3&&!q.why||s===q.state)&&(!val("gcGrade")||val("gcGrade")===q.grade)&&(questName(q.id)+" "+q.id+" "+q.prev.join(" ")).includes(val("gcFind").trim());});
    const draw=gridPager(filter,10,"gcJobs",q=>{
      const disabled=q.why||q.state===2||val("gcCommand")==="accept"&&q.state!==0||val("gcCommand")==="ready"&&(q.state!==1||q.left===0);
      return '<label class="gc-row"><input type="checkbox" data-quest="'+q.id+'" '+(disabled?"disabled":"")+(ids.has(q.id)?" checked":"")+'><span>'+
        esc(questName(q.id))+small("#"+q.id+" · Lv."+q.min+" · "+(gradeNames[q.grade]||q.grade)+(q.prev.length?" · 前置 "+q.prev.join(" / "):""))+
        small(q.why||(q.state===1?"剩余目标值 "+q.left:"提交时复核前置"))+'</span><b>'+(q.state===1&&!q.left?"可交付":state[q.state])+'</b></label>';
    });
    by("gcJobs").addEventListener("input",e=>{let n=Number(e.target.dataset.quest);if(n)(e.target.checked?ids.add(n):ids.delete(n));});
    for(const k of ["gcFind","gcStatus","gcGrade","gcCommand"])on(k,()=>{ids.clear();draw();});
    by("gcPage").onclick=()=>{by("gcJobs").querySelectorAll("input:not(:disabled)").forEach(i=>{if(ids.size<64){i.checked=true;ids.add(Number(i.dataset.quest));}});update();};
    by("gcNone").onclick=()=>{ids.clear();draw();update();};
 }
 function guild(){
   const groups=d.groups;
   if(!groups.length&&d.left<0){readOnly(text("本机还没有公会。请先在游戏内创建或加入公会。"));return;}
   split(select("gcGuild","选择公会",[...groups.map(g=>[g.id,g.name+" · "+g.rank+" Lv."+g.level]),...(d.left>=0&&!d.own?[[0,"当前角色退会冷却"]]:[])],d.own),()=>{
      const id=asNum("gcGuild"),g=groups.find(i=>i.id===id);
      if(!g){sub(text("清除所选角色的退会等待时间。"),()=>propose({action:"cooldown"},"清除冷却",[["角色",role.name]]));return;}
      sub(select("gcAction","操作",[["update","修改公会数据"],...(g.promotion?[[ "finish","立即完成进行中的升级"]]:[])])+
       '<div id="gcGuildEdit"></div>'+title("公会成员")+rows(g.members.map(m=>kv(m.name+(m.leader?" · 会长":""),"Lv."+m.level,"本周 "+m.points+" · 本月 "+m.monthly))));
      function render(){
        const finish=val("gcAction")==="finish";
        by("gcGuildEdit").innerHTML=finish?text("原定完成时间 "+time(g.promotion)):pair(field("gcXP","经验",g.xp,0,g.maxXp),field("gcFunds","资金",g.funds,0,g.maxFunds))+
        field("gcCrystal","结晶体",g.crystals,0,5000)+select("gcMember","调整本周贡献",[[0,"不调整"],...g.members.map(m=>[m.id,m.name])])+'<div id="gcPoints"></div>';
        if(!finish)on("gcMember",()=>{
          const m=g.members.find(x=>x.id===asNum("gcMember"));
          by("gcPoints").innerHTML=m?field("gcPoint","本周贡献",m.points,0,1000000):"";
        });
        update=()=>{
           const args={action:val("gcAction"),id},details=[["公会",g.name]];
           if(!finish){
              Object.assign(args,{xp:num("gcXP"),funds:num("gcFunds"),crystals:num("gcCrystal")});
              details.push(["经验",fmt(args.xp)],["资金",fmt(args.funds)],["结晶体",fmt(args.crystals)]);
              if(by("gcPoint")){args.member=asNum("gcMember");args.points=num("gcPoint");details.push([selectedText("gcMember"),"周贡献 "+fmt(args.points)]);}
           }
           propose(args,selectedText("gcAction"),details,"公会改动影响全体成员，请核对操作范围。");
        };update();
      }
      on("gcAction",render);render();
   },["gcGuild"]);
 }
function challenges(){
    view(select("gcReset","刷新分组",[["raids","攻坚次数"],["week","周常次数"],["daily","今日特奖"],["all","全部三组"]])+
       title("攻坚 · 今日 / 本周已用")+rows(d.raids.map(r=>kv(r.label,r.daily+" / "+r.weekly,r.label==="希洛克"&&d.hard?"困难已通关":"")))+
       title("周常与特奖 · 已用 / 上限")+rows([kv("希洛克征战",d.run+" / "+d.week,"今日 / 本周"),kv("启示之夜",d.daily[21]+" / "+d.weekly,"今天 / 账号本周"),
         ...d.counts.map(x=>kv(x.label,x.value+" / "+x.limit)),...[10,11,12,13,26].map(n=>kv("每日特奖 · 栏 "+n,d.daily[n]))])+tools(["counter","单项调整"]),
       ()=>propose({action:val("gcReset")},"刷新"+selectedText("gcReset"),[["范围",selectedText("gcReset")]],"清除所选组已用次数。周常含账号共享的启示之夜，保留历史成就及未领记录。",d.busy?"有未结算的副本，请先完成或放弃。":""));
 }
 function maps(){
   readOnly(find("gcFind","输入副本、区域、地图或任务编号")+text("按本版入场表显示可用难度。等级和剧情前置另行检查。本端没有独立的角色难度解锁记录。")+
     '<div id="gcMaps"></div>'+tools(["control/jobs","查询前置任务"],["control/challenges","攻坚与周常"]));
   const draw=gridPager(()=>d.maps.filter(x=>[x.id,x.gate,...x.active,...x.required,x.locked,...(x.mazes||[]).flatMap(m=>[m.first,m.boss])].some(v=>String(v).includes(val("gcFind").trim()))),12,"gcMaps",x=>{
     const diff=x.fixedDifficulty>=0?"固定 "+x.fixedDifficulty:"难度 "+range(0,7).filter(i=>x.difficultyMask&(1<<i)).join(" / ");
     const req=[...x.required,...(x.locked?[x.locked]:[])].map(questName);
     return kv("#"+x.id+" · 区域 "+x.gate,diff,"Lv."+x.level+" · 入场疲劳 "+x.startCost+
       (req.length?" · 需完成 "+req.join(" / "):"")+(!x.activeOk?" · 需接取 "+x.active.map(questName).join(" / "):"")+
       (x.mazes||[]).map(m=>" · 迷宫 "+m.maze+" · "+m.rooms+" 房 · "+m.first+" → "+m.boss).join(""));
   });
   on("gcFind",draw);
 }
 function team(){
   const seats=a=>a?.map(s=>s.character?"角色 "+s.character:s.mercenary?"佣兵 "+s.mercenary:"空位").join("、")||"未编队";
   readOnly(rows([kv(d.name||"未命名冒险团","Lv."+d.level,fmt(d.characterCount)+" 角色 · 登录 "+fmt(d.loginDays)+" 天"),
       kv("经验",fmt(d.experience),"成长胶囊 "+fmt(d.capsule)),kv("冒险硬币",fmt(d.coins),"点数 "+fmt(d.points)+" · 荣耀 "+fmt(d.glory))])+
       title("佣兵 · "+d.mercenaries.length)+rows(d.mercenaries.map(m=>kv("#"+m.id+" · 职业 "+m.job+" / "+m.grow,"品级 "+m.grade+" · 经验 "+fmt(m.exp),
        "已领奖至 "+m.rewardLevel+" 级 · 重组 "+m.count+" 次 · "+(m.rest*1000>Date.now()?"休息至 "+time(m.rest):"可用"))))+
       title("编队")+rows([kv("当前编队",seats(d.current?.seats)),...d.presets.map(p=>kv(p.name||"队伍 "+p.index,seats(p.seats)))])+
       title("讨伐中")+rows(d.runs.map(r=>kv("副本 #"+r.dungeon,r.ready?"可结算":"进行中",seats(r.seats)+" · "+time(r.startedAt)+" 至 "+time(r.endsAt))))+
       title("已通关区域")+text(d.cleared.join("、")||"暂无记录")+tools(["control/guild","公会管理"]));
 }
 ({role:profile,bag,cargo:bag,affix,send:gift,closet:gift,jade,post,jobs,guild,maps,team,challenges,rates,perks})[panel]();
};
