"use strict";
// 这里只描述本版已找到的处理路径。编号、名称和状态一律来自 events-status。
// 关联按钮只切换查看对象，绝不勾选关联项。原生侧依据见 OPS-0003/03-全服活动修复。
function mountGmEvents({data,view,by,esc,btn,screen,preview,review,dialog,showInfo}){
  const notes=new Map([
    [2631,{type:"魂·异界",path:true,links:[2520],aliases:["彼方次元","圣者之鸣号","船长鲁特","次元任务","次元遗物"],
      help:"开启后下次开始游戏时生效。100 级角色找旅馆右侧的船长鲁特接任务，换到专属频道，在船上继续对话。按 M 穿戴遗物，按 Ins 查看每天 3 张任务图。从船尾单人进图，选本评级的难度，完成任务后到邮箱收礼盒。次元 50 级可换职业转换书，在普通频道的赛丽亚房间使用。保留觉醒阶段并重置技能点。"}],
    [2637,{type:"熊猫翻牌",may:true,path:true,links:[143],aliases:["胖萌熊猫侠","熊猫硬币","竹子硬币","翻牌"],
      help:"从活动图标或赛丽亚旅馆的胖萌熊猫侠开始。每天 1 次，通关 5 次推荐地下城后可重置 1 次。30 秒内配对，前 3 对每对给 1 枚熊猫硬币，后 3 对每对给 1 枚竹子硬币。正常结束后查收邮件，中途退出会消耗机会。"}],
    [143,{type:"推荐图任务",may:true,partial:true,links:[2637],aliases:["美罐","遗迹调查团员","碎片","袖珍罐"],
      help:"通关推荐地下城，每天 3 次领 20 片，每周 20 次领 50 片，累计 100 次领 200 片。累计消耗 1000 点疲劳再领 200 片，每周最多计入 500 点。点领取后查收邮件，找赛丽亚旅馆的美罐兑换。推荐图怪物另按本版可堆叠物掉率抽取，每天最多拾取 40 片。追击药水在城镇使用，单人进入对应地下城生效。"}],
    [320,{type:"每日赠礼",path:true,repair:"合金战士初上阵",
      help:"在赛丽亚房间找 AT-SO 步行者对话，礼盒寄到游戏邮箱。每账号每天一次，北京时间 06:00 刷新。成长秘药限 1 至 99 级合金战士使用。"}],
    [2107,{type:"角色成长",path:true,repair:"成长加速作战",aliases:["368","851","升级加速作战","刃影之歌"],
      help:"在「指定活动角色」中选「创建新角色参加」即可报名，也可指定已有 1 至 99 级角色。普通建角不自动参加。启用 100CN典藏MOD 后，同账号可分别报名，1 级起每次单人进入允许转换的城镇都会提示。误关可在城镇普通聊天输入「转换成长加速」，未报名可输入「参加成长加速」。选择「以后转换」或「取消」继续剧情。选择「立即转换」后重新选图，满级前无法转回剧情。提示转职时请先转职。首盒和各档奖励按角色独立领取，提升任务从 100 级开始。未启用典藏时按原版 2 至 99 级条件提示。停用典藏只保留首位角色参与，重新启用恢复其他角色的进度。成长资源地下城每日次数仍按账号共享。100 级后看 #851 提升任务，找教官接 8895、8896。施放职业技能、登记强化装备等操作会记录进度。领取后查看游戏邮箱和消息栏。"}],
    [2520,{type:"探险记",path:true,links:[2631],aliases:["通行证"],
      help:"在城镇打开探险记，完成任务累积经验，按等级和奖励路线领取。普通和高级奖励支持单领与全部领取。领取后看到账提示，空间不足可整理背包再试。魂·异界通关任务需要同时开启 #2631。"}],
    [10003,{type:"城镇任务",path:true,links:[4188,4180,4181,4182],aliases:["精灵村","传送门","世界树之叶"],
      help:"从赛丽亚房间的传送门进入精灵村。1 至 100 级角色可依次完成 9758、9759，每项奖励 7 片世界树之叶，任务进度按账号共享。村内三位 NPC 各有独立活动。"}],
    [389,{type:"流浪之旅",path:true,links:[615],aliases:["DNF畅玩探索","阿拉德流浪之旅","土罐的特制金币"],
      help:"从活动窗口查看每日、每周和挑战任务。登录、在线、击败怪物、拾取和通关分别记录。领奖后用土罐的特制金币在 #615 兑换袖珍罐。"}],
    [427,{type:"缝纫制作",path:true,
      help:"在商城购买材料，回普通城镇或赛丽亚房间使用 1 台奇迹缝纫机和 2 个奇迹线团。请为装扮和礼盒分别预留空间。装扮直接进装扮栏，礼盒看到账提示。打开套装礼盒时按原界面选择职业、颜色和属性。"}],
    [601,{type:"像素经营",path:true,aliases:["复古像素碎片"],help:"从活动窗口或赛丽亚旅馆的像素勇士进入。建造、生产、接待顾客和远征会推进任务。每日有 4 项任务，另有 18 项成就。9 座特殊建筑达到 15 级可领奖。收取邮件后用复古像素碎片兑换物品。"}],
    [615,{type:"袖珍罐商店",path:true,links:[389,2636],
      help:"土罐的特制金币来自 #389 流浪之旅。木罐每天首次免费，免费时不加能量。火罐、水罐、美罐各自不重复出货。累计能量另有 5 档奖励。"}],
    [2403,{type:"材料收集",path:true,aliases:["黄金之沙","神秘之瞳","探险迷妹","蕴含魔力的细沙","祈愿"],help:"在推荐地下城收集细沙，9 份细沙可换一枚神秘之瞳。到赛丽亚旅馆找探险迷妹，选择两枚神秘之瞳祈愿，按祈愿次数领取累计奖励。"}],
    [313,{type:"在线计时",path:true,aliases:["在线泡点","累积在线得好礼","在线奖励","HoneyTime","左上角"],help:"点击左上角「累积在线得好礼」手动领奖。账号每天在线 30、60、90、120 分钟可依次领取引导石、复活币、守护珠和装备提升礼盒。满 120 分钟计一天，累积 5、10、15、20 天另有奖励。每天早 6 点刷新当天进度，离线不计时，奖励寄到领取角色的邮箱。"}],
    [2208,{type:"每周签到",path:true,aliases:["周周惊喜乐开怀","补签","累计签到","13周年印章"],links:[2557],
      help:"17 级起，每周通关 4 次推荐地下城，点「领取」签到。漏签可额外通关 20 次补一次，最多补 2 次。共 7 格，第 7 周后仍能继续签到，每周四 6 点刷新。累计 3 周和 6 周后点「领取累积签到」，奖励发至邮箱。"}],
    [2347,{type:"材料制作",path:true,aliases:["卡妮娜","消暑果汁","果汁机","榨汁机"],help:"在赛丽亚旅馆的果汁机使用已持有的水果，每次任选三份制作。史诗Buff药剂可在城镇使用，每次 10 分钟，效果不可叠加。"}],
    [2365,{type:"竞猜",path:true,aliases:["土罐骑士","艾莉亚","骑士大晶体","兰斯洛特COS装扮"],help:"50 级起，找赛丽亚旅馆的艾莉亚。推荐地下城的土罐骑士掉落碎片。5 个碎片换 1 个活动晶体，10 个无色小晶块换 1 个普通晶体。随时可参与。首笔支援后有 45 秒可追加，再封盘 5 秒，比赛 45 秒。展示赛果 15 秒后可开下一场。每角色每场最多 1000 个晶体，先用活动晶体。参与和获胜奖励请查收邮件。出现概率、赛果权重和单机倍率为暂定值。"}],
    [2370,{type:"花篮签到",path:true,aliases:["赛丽亚的瑰丽花篮"],
      help:"17 级起，每天通关 2 次推荐地下城，再打开花篮签到。周六、周日一次签两格，最多 32 格。累计 8、16、24、32 格的奖励要单独点击领取。每日 6 点刷新，到账与使用待实测。"}],
    [2483,{type:"优享购买入口",links:[2484],help:"与 #2484 同开后，角色可在城镇通过原商城花 4900 点券购买第 8 季账号特权，有效期 30 天。合约生效期间不能重复购买。关闭购买入口仍保留已有合约。"}],
    [2484,{type:"优享特权",links:[2483],help:"需有有效合约。第 8 季每日礼盒和累计登录 5、15、25 天的奖励放入消耗品栏。每天限一个角色租装，次日早 6 点到期。另有个人传送、入场材料减免、指定副本增益和通关奖励。开启活动不会自动购买。"}],
    [2535,{type:"未央入口",path:true,aliases:["五陵","李博士","神秘的图纸"],help:"完成「神秘的图纸」后，从赛丽亚旅馆右侧传送阵去五陵，100 级找李博士。从云珂处放入司南进入未央幻境。关闭后停止新入场、未央商店、合成和分解。已入场的队伍仍可结算。"}],
    [2552,{type:"冥域入口",path:true,aliases:["黑色魔物的庭院","黑色魔物的痕迹","御魔值"],help:"100 级完成「仍未结束的威胁」后前往冥域时空频道。通关痕迹消耗 5 点御魔值，每天 6 点恢复 150 点，上限 300。庭院 20 层全天开放。各角色分别推进，每层每账号每周首次通关寄信一次。账号合计 110 点贡献时，成功礼盒寄到达标角色的邮箱。未达标且有贡献时，周四 6 点后首次回城寄参与礼盒。两种周奖只发一种。"}],
    [2557,{type:"飞空艇",path:true,links:[2208],aliases:["13周年印章","莎窦麦","港口"],help:"从活动窗口组建船队，航行、交易、探险和战斗。每日和累计任务分开领取。收取邮件后可用 13 周年印章到赛丽亚旅馆找莎窦麦兑换。发现 7 座、8 座港口时商店会增加商品。"}],
    [2615,{type:"每周任务",path:true,links:[2520],help:"打开每周任务。积分达到 20、40、60、80、100 时，分别点击对应档位领取邮件。每周最多 3 个角色领取，每周四早 6 点刷新。领取 100 积分奖励时，已开启的探险记会同步记录委托完成进度。"}],
    [2636,{type:"笔记本",path:true,links:[615],aliases:["解封咒书","土罐的钥匙","土罐的经典袖珍罐"],
      help:"在赛丽亚商店「其他」页用 1 本解封咒书换 1 个钥匙礼盒，内有 2 把钥匙。城镇中用 1 本笔记本和 1 把钥匙合成 1 个袖珍罐。可单开或十连，均消耗实际持有的罐子。"}],
    [4171,{type:"命运抉择",path:true,aliases:["混沌吞噬印章","七大原罪","纯血者光环","混沌之门","欧贝斯","露西尔"],help:"100 级起，在赛丽亚旅馆找欧贝斯完成 8884，再接取 8885。进入活动城镇找露西尔交任务并接取 8886，通关第五阶段后向她交付。每天 6 点刷新五阶段奖励。每周首次击败精英或领主可读一章，共六章。七大原罪达到 6 万点并最终通关，每账号可领一次纯血者光环礼盒。神话变换凭证礼盒需 60 枚印章，变换后不保留原件打造和词条。混沌之门背景券需 30 枚印章。离开旅馆后在城镇用券，再到选角设置的「背景画面设置 → 特殊画面」里选用。已学的旧背景保留原期限。"}],
    [4180,{type:"精灵战歌",path:true,portal:true,aliases:["伽拉德","长老","研究点"],links:[10003,4182,4181,4188],
      help:"进精灵村找长老伽拉德。每天基础 5 次，建造、招募和研究后挑战 30 波。结束后按今天新增的过关进度寄送世界树之叶。长老出售追加参与券，每张 1 片叶子，每账号每天限购 3 张。"}],
    [4181,{type:"宝戒镶嵌",path:true,portal:true,aliases:["精灵宝戒手工坊","佩雅诺","精灵的宝石袋","精灵宝石自选礼盒"],links:[10003,4182,4180,4188],
      help:"17 级起刷推荐地下城可获得精灵的宝石袋。进入精灵村找佩雅诺，选 3 种不同宝石镶嵌。效果由账号内角色共享。解除后不返还宝石。世界树按成功镶嵌次数和不同搭配分别计数。35 种搭配均已接入，实战效果待确认。保持 #4182 开启，集齐 35 种后到世界树挑战任务领取 300 片世界树之叶，奖励寄到邮箱。"}],
    [4182,{type:"世界树",portal:true,path:true,links:[4180,4181,4188,10003],aliases:["世界树重生"],
      help:"从 #10003 进入精灵村，找长老用世界树之叶兑换。4 项每日任务、4 项每周任务和 10 项挑战要分别点击领取。积分跨档后自动寄送奖励，共 12 档。宝戒相关任务依赖 #4181。挑战按世界树开启时记录的不同搭配计算，重复镶嵌不会增加图鉴格数。"}],
    [4188,{type:"限时闯关",path:true,portal:true,aliases:["格鲁芬","复原计划","铁匠","精灵香料"],links:[10003,4182,4180,4181],
      help:"进精灵村找铁匠格鲁芬。单人共 20 关，首关「复原计划」限时 45 秒，过关解锁下一关。首通与重玩礼盒不同。收到研究点道具后使用，才能在精灵战歌里加点。"}],
    [368,{type:"选角入口",links:[851],help:"当前服务未返回 #2107。单开此入口无法确认角色指定和等级奖励。"}],
    [851,{type:"提升任务",links:[368],help:"当前服务未返回 #2107。单开此入口无法确认提升任务和领奖。"}]
  ]);
  const unknown={type:"其他活动",help:"保留服务端提供的设置。入口、参与条件和奖励尚待核实。"};
  const note=e=>notes.get(e.id)??unknown;
  const support=e=>note(e).path?"有参与处理":note(e).independent?"独立玩法":note(e).partial?"部分接入":"玩法待核";
  const order=[2637,143,10003,4182,4188,4180,2208,2370,313,2403,2347,601,2557,2365,389,615,2636,2615,320,2107,2520,2631,427];
  const rank=e=>{const i=order.indexOf(e.id);return i<0?order.length:i;};
  const combined=data.events.some(e=>e.id===2107);
  const list=data.events.filter(e=>![295,414,462,482,2449,2646].includes(e.id)&&(!combined||![368,851].includes(e.id)))
    .map(e=>e.id===2347?{...e,name:"消暑果汁机"}:e)
    .sort((a,b)=>rank(a)-rank(b)||a.id-b.id);
  const item=id=>list.find(e=>e.id===id);
  // 旅馆入口位于 #320 的地图内。单独发现一张商品表，还不能说明地图也已应用。
  const gate=new Set([143,10003,601,2347,2403,2365,2557,2631]);
  const repaired=e=>!!note(e).repair||!!data.builtInEvents?.includes(e.id);
  const detected=e=>!data.repairPending&&(!gate.has(e.id)||data.applied?.includes(320))&&
    (e.id===10003||data.applied?.includes(e.id));
  const uncertain=e=>repaired(e)&&!detected(e);
  const label=e=>"#"+e.id+" "+e.name;
  const toggle=(id,title,on)=>'<label class="gm-toggle"><input id="'+id+'" type="checkbox" role="switch" '+(on?"checked":"")+'><span>'+esc(title)+'</span></label>';
  const switches=on=>on?"开启":"关闭";
  const statuses={disabled:"已关闭",paused:"已开 · 暂停",active:"全天开放"};
  const status=(e,master)=>!e.enabled?"disabled":master?"active":"paused";
  const options=[["all","全部状态"],["may","5 月 26 日新增"],["enabled","单项已开"],["disabled","单项已关"],["active","开放中"],
    ["paused","总开关暂停"],["fixed","内置修复"],["uncertain","资源待核"],
    ["path","有参与处理"],["partial","部分接入"],["independent","独立玩法"],["unknown","玩法待核"]];
  screen("游戏内活动","开关对全部角色生效。开启后全天可参与，任务前置、累计时间和领取次数仍有效。",
    '<div class="gm-master">'+toggle("masterEnabled","活动总开关",data.masterEnabled)+'<span id="masterCount"></span></div>'+
    '<div class="gm-lookup"><input type="search" id="eventQuery" class="control" aria-label="搜索活动" placeholder="活动名或编号" maxlength="60">'+
    '<select id="eventFilter" aria-label="筛选活动" class="control">'+options.map(([value,text])=>'<option value="'+value+'">'+text+'</option>').join("")+'</select></div>'+
    '<div class="gm-event-list" id="eventRows" aria-label="本机活动"></div>'+
    '<div class="gm-legend" id="eventLegend"></div>');
  const edit=document.createElement("section");
  edit.id="eventEdit";edit.className="fields";review.before(edit);
  const master=by("masterEnabled"),rows=by("eventRows"),query=by("eventQuery"),filter=by("eventFilter");
  let current=item(view.id),changed=false;
  query.value=view.query;filter.value=options.some(([key])=>key===view.filter)?view.filter:"all";
  const dirty=()=>changed||master.checked!==data.masterEnabled;
  const norm=v=>String(v).normalize("NFKC").replace(/\s+/g,"").toLowerCase();
  function matches(e,now){
    const q=norm(query.value).replace(/^#/,"");
    if(q&&![e.name,e.id,...(note(e).aliases??[])].some(value=>norm(value).includes(q)))return false;
    switch(filter.value){
      case "all":return true;
      case "may":return !!note(e).may;
      case "enabled":return e.enabled;
      case "disabled":return !e.enabled;
      case "fixed":return repaired(e);
      case "uncertain":return uncertain(e);
      case "path":case "partial":case "independent":return !!note(e)[filter.value];
      case "unknown":return !note(e).path&&!note(e).partial&&!note(e).independent;
      default:return status(e,data.masterEnabled,now)===filter.value;
    }
  }
  function renderRows(now){
    const filtered=list.filter(e=>matches(e,now));
    const pinned=!!current&&!filtered.includes(current);
    const shown=pinned?[current,...filtered]:filtered;
    const focused=document.activeElement?.dataset.event;
    rows.innerHTML=shown.map(e=>{
      const saved=status(e,data.masterEnabled,now),pin=pinned&&e===current;
      const detail=pin?"筛选外 · 编辑中":uncertain(e)?"修复资源待核":
        note(e).type+" · "+support(e);
      return '<button type="button" data-event="'+e.id+'" class="'+(pin?"gm-pinned":"")+'" aria-pressed="'+(e===current)+'">'+
        '<span>'+esc(e.name)+'<small class="'+(pin||uncertain(e)?"gm-caution":"")+'">#'+e.id+'　'+esc(detail)+'</small></span>'+
        '<span class="'+(saved==="active"?"gm-online":"")+'">'+statuses[saved]+'</span></button>';
    }).join("")+(filtered.length?"":"<p>没有符合条件的活动，请调整搜索或筛选。</p>");
    if(focused)rows.querySelector('button[data-event="'+focused+'"]')?.focus({preventScroll:true});
    by("eventLegend").textContent=(pinned?"已保留正在编辑的活动。":"")+"匹配 "+filtered.length+" / "+list.length+
      " 项。列表显示已保存的状态。关闭总开关会保留单项选择。";
  }
  function repairInfo(e){
    if(!repaired(e))return "";
    const title="「"+esc(note(e).repair??e.name)+"」";
    if(detected(e))return '<div class="gm-legend gm-confirmed">'+title+'内置修复已应用。</div>';
    const reason=data.repairPending?"内置修复待应用。":"尚未确认客户端已应用内置修复。";
    return '<div class="gm-legend gm-caution">'+title+reason+'下次点「开始游戏」时会自动应用。</div>';
  }
  function showEditor(e){
    current=e;view.id=e?.id??null;changed=false;
    if(!e){edit.innerHTML="<p>请选择要调整的活动。仍可单独修改总开关。</p>";return;}
    const meta=note(e);
    const links=(meta.links??[]).map(item).filter(Boolean);
    edit.innerHTML='<div class="gm-event-title"><h2>'+esc(e.name)+'</h2>'+toggle("eventEnabled","单项开关",e.enabled)+'</div>'+
      '<div class="gm-event-help"><b>#'+e.id+' · '+esc(meta.type)+' · '+support(e)+(meta.path?"，待实测":"")+'</b><p>'+esc(meta.help)+'</p>'+
      (links.length?'<div class="gm-related gm-legend">相关活动'+links.map(x=>'<button type="button" data-link="'+x.id+'" title="'+esc(x.name)+'">#'+x.id+" "+esc(note(x).type)+'</button>').join("")+'</div>':"")+
      (meta.portal||e.id===10003?'<p id="portalStatus" class="gm-legend"></p>':"")+'</div>'+
      (e.id===2107?'<details class="gm-event-help"><summary>查看资源图门槛与掉落（单机暂定）</summary>'+
          '<p>每次消耗 1 张成长数据卡。以下数量和概率为单机暂定值。每次击败领主，除保底外最多再掉 1 件，列出的额外概率互斥。</p>'+
          '<p><b>毁灭之地</b>　名望 5000，每天 10 次<br>黑夜残息 1 个。另有黑夜圣痕 20%、稀有符文盒 10%、圣痕护石盒 5%、光芒圣痕神器护石盒 2%。</p>'+
          '<p><b>混沌将至</b>　名望 5000，每天 10 次<br>绝望矿石 3 个。另有浓烈的绝望矿石 20%、恐怖之瞳 5%、绯红恐怖之瞳 2%。</p>'+
          '<p><b>无形之痕</b>　名望 9300，每天 5 次<br>紫英花瓣 1 个。另有精巧的紫英花瓣 20%、金光细沙 25%。</p>'+
          '<p><b>混沌再临</b>　名望 10000，每天 5 次<br>混沌灵念 1 个。另有哀嚎的混沌灵念 20%、金光细沙 25%。</p>'+
          '<p>次数按账号、地图分别计算，北京时间每天 06:00 刷新。请在房间内拾取物品。</p></details>':"")+
      repairInfo(e)+
      '<div class="gm-legend" id="eventSchedule"></div>';
  }
  function choose(e,scroll=true){
    showEditor(e);renderRows(Date.now());update();
    if(scroll)rows.querySelector('[aria-pressed="true"]')?.scrollIntoView({block:"nearest"});
  }
  function filterList(){
    view.query=query.value;view.filter=filter.value;
    const now=Date.now();
    if(!changed&&(!current||!matches(current,now)))showEditor(list.find(e=>matches(e,now)));
    renderRows(now);update();
    rows.scrollTop=0;
    if(current&&matches(current,now))rows.querySelector('[aria-pressed="true"]')?.scrollIntoView({block:"nearest"});
  }
  function discard(action,finish,onlyItem=false){
    const body=onlyItem?"放弃当前单项的修改，保留总开关的选择。":"还没有保存。继续会放弃本页的开关修改。";
    dialog("放弃修改并"+action+"？","<p>"+body+"</p><div class='gm-actions'>"+btn("stayHere","继续编辑")+btn("discardEvent","放弃并"+action)+"</div>");
    by("stayHere").onclick=()=>by("pop").close();
    by("discardEvent").onclick=()=>{by("pop").close();finish();};
    by("stayHere").focus();
  }
  function switchTo(e,related=false){
    if(!e||e===current)return;
    const finish=()=>{
      if(related&&!matches(e,Date.now())){
        query.value=view.query="";filter.value=view.filter="all";
      }
      choose(e);
    };
    if(changed)discard("切换",finish,true);
    else finish();
  }
  rows.onclick=evt=>switchTo(item(Number(evt.target.closest("button[data-event]")?.dataset.event)));
  query.oninput=filterList;filter.onchange=filterList;
  edit.onclick=evt=>{
    const link=evt.target.closest("button[data-link]");
    if(link)switchTo(item(Number(link.dataset.link)),true);
  };

  function update(){
    const enabled=master.checked,masterChange=enabled!==data.masterEnabled,now=Date.now();
    const args={masterEnabled:enabled},details=[],hints=[];
    let warning="";
    changed=!!current&&by("eventEnabled").checked!==current.enabled;
    if(masterChange)details.push(["活动总开关",switches(data.masterEnabled)+" → "+switches(enabled)]);
    const next=list.map(e=>changed&&current===e?{...e,enabled:!e.enabled}:e);
    const pending=current&&next.find(e=>e.id===current.id);
    if(pending){
      by("eventSchedule").textContent=pending.enabled&&enabled?
        "开启后全天可参加。新入口和内置资料会在下次开始游戏时应用。":
        "当前设置下已暂停，保存的进度和领取记录保留。";
      if(changed){
        args.event={id:pending.id,enabled:pending.enabled};
        details.push(["调整活动",label(current)],["单项开关",switches(current.enabled)+" → "+switches(pending.enabled)]);
        if(current.id===2107)details.push(["关联入口","#368 选角、#851 提升任务"]);
        hints.push("保存后本项为「"+statuses[status(pending,enabled,now)]+"」。");
      }
    }
    const before=list.filter(e=>status(e,data.masterEnabled,now)==="active");
    const after=next.filter(e=>status(e,enabled,now)==="active");
    const portal=next.find(e=>e.id===10003);
    const blocked=next.filter(e=>note(e).portal&&e.enabled&&!portal?.enabled);
    const portalNote=document.getElementById("portalStatus");
    if(portalNote){
      const affected=blocked.filter(e=>pending.id===10003||e.id===pending.id);
      const state=portal?statuses[status(portal,enabled,now)]:"当前服务未提供";
      portalNote.classList.toggle("gm-caution",affected.length>0);
      portalNote.textContent="精灵村传送门 #10003　"+state+(affected.length?
        "。要进入 "+affected.map(e=>"#"+e.id).join("、")+"，请一并开启传送门。":"。");
    }
    if(enabled&&dirty()&&blocked.length&&(masterChange||current?.id===10003||blocked.includes(pending)))
      hints.push("精灵村传送门 #10003 仍关闭，"+blocked.map(e=>"#"+e.id).join("、")+" 暂时无法从旅馆进入。");
    const count=by("masterCount");
    count.classList.toggle("pending",dirty());
    count.textContent=(dirty()?"保存后 ":"已保存 ")+after.length+" / "+list.length+" 项开放";
    if(!dirty())warning="切换总开关或单项开关后可保存。";
    if(masterChange){
      details.push(["当前开放",before.length+" → "+after.length+" 项"]);
      if(enabled){
        if(after.length)details.push(["将开放",after.map(label).join("、")]);
        hints.push("全部角色当前将开放 "+after.length+" 项。");
      }else{
        if(before.length)details.push(["将暂停",before.map(label).join("、")]);
        hints.push("受控活动将暂停，单项设置仍会保留。");
      }
      hints.push("常驻团本不受影响。");
    }
    const affected=masterChange&&enabled?[...after]:[];
    const jar=next.find(e=>e.id===143);
    if(enabled&&portal?.enabled&&jar?.enabled&&
        (masterChange||changed&&[143,10003].includes(current?.id)))
      hints.push("下次点「开始游戏」时，美罐会移到精灵村入口左侧。");
    if(changed&&pending.enabled&&!affected.includes(pending))affected.push(pending);
    if(affected.some(e=>!note(e).path))hints.push("部分玩法或奖励待核实。");
    if(dirty())hints.push("重新点「开始游戏」会应用内置资料，保留已有领取记录。");
    preview({op:"events-update",args,action:"保存活动",rows:details,warning,info:hints.join("")});
  }
  master.oninput=update;
  edit.oninput=()=>{
    const wasChanged=changed;
    update();
    if(wasChanged&&!changed&&!matches(current,Date.now()))filterList();
  };
  // 重新读取后尽量保留原选择。若刚改过的开关已不符合原筛选，只清除挡住它的条件。
  if(current&&!matches(current,Date.now())){
    filter.value=view.filter="all";
    if(!matches(current,Date.now()))query.value=view.query="";
  }
  choose(current??list.find(e=>matches(e,Date.now())));
  return {dirty,discard,dispose(){edit.remove();}};
}
