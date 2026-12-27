"""Unity에서 Test 씬을 Play한 상태로 실행. 첫 방 3웨이브·드로우·마나·웨이브 사이 보존을 검사한다.
현재 모험은 검사 중 새 모험으로 초기화된다. 동기 검사는 CombatChecks.Run()을 먼저 실행한다."""
from pathlib import Path
import json
import subprocess
import time

project = Path(__file__).resolve().parents[4]
prefix = '''var s=UnityEngine.Object.FindAnyObjectByType<StageManager>();
var t=s.turns;var h=t.hand;var b=t.battle;var e=b.GetComponent<CardEffectResolver>();
var db=b.GetComponent<CardDatabase>();var d=db.CurrentDeck;
void Check(bool ok,string why){if(!ok)throw new System.Exception(why);}
BattleMonster M(int i){return (BattleMonster)b.enemies[i];}
void KillAll(){for(int i=0;i<b.enemies.Count;i++)e.DamageEnemy(b.enemies[i],9999,true,null,true);}
'''


def run(code):
    result = subprocess.run(['unity', 'command', 'script', 'eval', prefix + code,
        '--project-path', str(project), '--format', 'json', '--timeout', '60'], capture_output=True, text=True)
    if result.returncode:
        raise RuntimeError(result.stdout + result.stderr)
    return json.loads(result.stdout)


def wait(expression):
    for _ in range(60):
        if run('return ' + expression + ';') is True:
            return
        time.sleep(.1)
    raise AssertionError('Timeout: ' + expression)


def passed(name):
    print('PASS: ' + name, flush=True)


print(run('return CombatChecks.Run();'), flush=True)

run('''UnityEngine.Time.timeScale=1;s.StartNewRun(CharacterClass.Warrior);t.enemyActionDelay=0.03f;
RoomNode first=null;foreach(var r in s.map.rooms)if(r.floor==0&&s.map.CanSelectRoom(r)){first=r;break;}
Check(first!=null,"no floor0 room");s.map.SelectRoom(first);return true;''')
wait('h.CanUseCards()')
run('''Check(s.CurrentRoom.floor==0 && t.UsesFirstBattleWaves && t.WaveCount==3 && t.WaveIndex==0,"first room uses 3 waves");
Check(M(0).kind==MonsterKind.PairHand && M(1).kind==MonsterKind.PairHand && M(2).Health==0,"wave1 = pair hand x2");
Check(d.handCards.Count==5 && b.Mana==3 && b.maxMana==3,"first turn draws 5, mana 3");return true;''')
passed('wave 1, first-turn draw 5 and mana 3')

# 웨이브 사이 보존 확인용: 체력 감소, 한 장 소멸, 기세 1
run('''b.Health=b.Health-7;var c=d.handCards[0];d.handCards.Remove(c);d.exhaustPile.Add(c);e.momentum=1;
KillAll();return true;''')
wait('t.WaveIndex==1 && h.CanUseCards()')
run('''Check(t.IsBattleRunning && b.Health==b.MaxHealth-7,"HP kept between waves");
Check(d.exhaustPile.Count==1 && e.momentum==1,"exhaust pile and player state kept");
Check(d.handCards.Count==3 && b.maxMana==4 && b.Mana==4,"next wave is a normal turn: draw 3, mana +1");
Check(M(0).kind==MonsterKind.PairHand && M(1).kind==MonsterKind.PairHand && M(2).kind==MonsterKind.SignHolder,"wave2 composition");
return true;''')
passed('wave 2 keeps HP, deck, exhaust, momentum; draw 3, mana 4')

run('KillAll();return true;')
wait('t.WaveIndex==2 && h.CanUseCards()')
run('''Check(M(0).kind==MonsterKind.PairHand && M(1).kind==MonsterKind.SignHolder && M(2).kind==MonsterKind.Clown,"wave3 composition");
Check(b.maxMana==5 && t.IsBattleRunning,"wave3 mana 5");return true;''')
passed('wave 3 composition')

# 몬스터 턴 한 번: 이번 턴에 소환된 짝손이는 행동하지 않는다
run('''e.DamageEnemy(M(0),9999,true,null,true);float hp=b.Health;b.Block=0;M(2).patternIndex=1;t.RequestEndPlayerTurn();return true;''')
wait('h.CurrentTurn==BattleTurn.Player && h.CanUseCards()')
run('''Check(M(0).kind==MonsterKind.PairHand && M(0).Health>0 && M(0).patternIndex==0,"summoned pair hand did not act this turn");
Check(b.maxMana==6,"mana 6 after monster turn");return true;''')
passed('sign holder summon, summoned monster waits a turn')

# 리뷰 P2 재현: signSummonCount=2, 슬롯0 짝손이가 폭발 덫으로 슬롯0·2를 함께 쓰러뜨림 → 팻말잡이가 둘 소환.
# 슬롯2는 턴 시작 행동 목록에 있었지만 새 생애이므로 이번 몬스터 턴에 행동하면 안 된다.
run('''b.monsterStats.signSummonCount=2;
M(0).health=3;M(0).patternIndex=0;M(0).breakGauge=0;M(0).stunTurns=0;M(0).outsideTurns=0;M(0).trap=true;M(0).explosiveTrap=true;
M(1).health=99;M(1).breakGauge=0;M(1).stunTurns=0;M(1).outsideTurns=0;M(2).health=3;M(2).block=0;
b.Health=b.MaxHealth;t.RequestEndPlayerTurn();return true;''')
wait('h.CurrentTurn==BattleTurn.Player && h.CanUseCards()')
run('''Check(M(0).kind==MonsterKind.PairHand && M(2).kind==MonsterKind.PairHand,"sign holder summoned two pair hands");
Check(M(0).patternIndex==0 && M(2).patternIndex==0 && M(2).lastAction=="","reused slots did not act on summon turn");
b.monsterStats.signSummonCount=1;return true;''')
passed('summon count 2 boundary: reused slot life does not act same turn')

run('KillAll();return true;')
wait('!t.IsBattleRunning')
run('''Check(t.Result==BattleResult.Victory && t.WaveIndex==2,"victory only after wave 3");return true;''')
passed('victory after third wave')

run('t.ConfirmResult();return true;')
run('''RoomNode next=null;foreach(var r in s.map.rooms)if(r.floor>0&&s.map.CanSelectRoom(r)&&(r.type==RoomType.Battle||r.type==RoomType.Boss)){next=r;break;}
if(next==null)return "skip";s.map.SelectRoom(next);return true;''')
if run('return s.CurrentRoom!=null && t.IsBattleRunning;') is True:
    wait('h.CanUseCards()')
    run('''Check(!t.UsesFirstBattleWaves && t.WaveCount==1 && M(0).kind==MonsterKind.Practice,"other rooms keep practice monsters");
Check(b.maxMana==3 && d.handCards.Count==5,"new stage resets mana 3 and draws 5");
Check(d.exhaustPile.Count==0,"new stage restores exhausted owned cards");return true;''')
    passed('next battle room: practice monsters, mana 3, draw 5')
else:
    print('SKIP: no reachable battle room on floor 1 in this map', flush=True)

run('s.StartNewRun(CharacterClass.Warrior);return true;')
print('ALL COMBAT WAVE CHECKS PASSED', flush=True)
