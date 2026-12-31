using System;
namespace FreshRoot;
public static class SirocoStory {
 public const uint Quest=12301,Dungeon=100000325,Map=100001118;
 public const ushort Terminal=402;
 public static bool TerminalReport(byte[] body)=>body.Length==74&&BitConverter.ToUInt32(body,0)==Terminal&&BitConverter.ToUInt16(body,4)==ushort.MaxValue&&body[30]==0&&body[68]==7;
 // 占位終點也會被全屏傷害搶先打死，客戶端之後不再補報電影銷毀，副本就卡住。
 // 本人擊殺或帶傷害統計的死亡同樣算退場，仍不給戰鬥獎勵；沒有統計的無主死亡不算。
 public static bool Killed(byte[] body,int owner)=>AwakeningTrial.DeathFrame(body)&&BitConverter.ToUInt32(body,0)==Terminal&&
  (BitConverter.ToUInt16(body,4)==owner||body[30]>0)&&body[68+14*body[30]] is 0 or 7;
 public static bool Ends(byte[] body,int owner)=>TerminalReport(body)||Killed(body,owner);
 internal static string SelfTest(){
  static byte[] Frame(uint actor,ushort owner,int details,byte reason){
   var b=new byte[74+14*details];BitConverter.GetBytes(actor).CopyTo(b,0);BitConverter.GetBytes(owner).CopyTo(b,4);
   b[30]=(byte)details;b[68+14*details]=reason;return b;
  }
  void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("scene-terminal-selftest FAIL "+name);}
  Check(Ends(Frame(402,ushort.MaxValue,0,7),7),"scene destroy");
  Check(Ends(Frame(402,7,0,0),7),"own kill");
  Check(Ends(Frame(402,ushort.MaxValue,1,0),7),"damaged");
  Check(!Ends(Frame(402,ushort.MaxValue,0,0),7),"unowned without damage");
  Check(!Ends(Frame(402,8,0,0),7),"other owner");
  Check(!Ends(Frame(403,7,0,0),7),"other actor");
  Check(!Ends(Frame(402,7,0,3),7),"other reason");
  Check(!Ends(new byte[10],7),"short");
  return "scene-terminal-selftest PASS cases=8";
 }
}
