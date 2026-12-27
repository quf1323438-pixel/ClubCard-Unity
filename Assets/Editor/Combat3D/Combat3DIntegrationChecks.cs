using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

// PM 전용 Play 검증. 현재 테스트 모험을 초기화하므로 일반 플레이 중에는 실행하지 않는다.
public static class Combat3DIntegrationChecks
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Combat3D integration: " + message);
    }

    static async Task Wait(Func<bool> predicate, string message, int milliseconds = 8000)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!predicate())
        {
            if (watch.ElapsedMilliseconds > milliseconds) throw new Exception("Timeout: " + message);
            await Task.Delay(25);
        }
    }

    // 각 직업은 새 Play 세션의 타이틀에서 호출한다. 실제 Frontend 버튼 이벤트 경로를 검사한다.
    public static async Task<string> RunJob(int index)
    {
        Check(Application.isPlaying, "Play required");
        FrontendChecks.Run(index);
        var stage = UnityEngine.Object.FindAnyObjectByType<StageManager>();
        var room = stage.map.rooms.First(r => r.floor == 0 && stage.map.CanSelectRoom(r));
        stage.map.SelectRoom(room);
        await Wait(() => stage.turns.hand.CanUseCards(), "initial draw");
        var director = stage.turns.presentation;
        Check(director != null, "director installed in Test scene");
        var player = director.world.PlayerActor();
        string[] models = { "Warrior", "Mage", "Archer" };
        string[] cards = { "001", "101", "201" };
        Check(player != null && player.name.Contains(models[index]), "correct job model " + models[index]);
        Check(player.Animator != null && player.Animator.runtimeAnimatorController != null, "Animator connected");
        Check(Mathf.Abs(player.MeasureHeight() - 2f) < .2f, "normalized model height");
        director.battle.Mana = 8; // 검증용: 자동 턴 종료·체력 대납 조건은 분리한다.
        foreach (var monster in director.battle.enemies.OfType<BattleMonster>())
            if (monster.health > 0) { monster.health = 200; monster.maxHealth = 200; }
        director.GiveTestCard(cards[index]);
        await Task.Delay(200);
        string reserve = CombatPresentationSetup.CheckRepresentativeStart();
        Check(reserve.StartsWith("PASS"), reserve);
        await Task.Delay(250);
        string framing = CombatPresentationSetup.CheckCloseupFraming();
        Check(framing.StartsWith("PASS"), framing);
        Check(player.Animator.GetCurrentAnimatorStateInfo(0).IsName("Attack"), "actual Animator Attack state");
        await Wait(() => !director.IsBusy, "attack recovery");
        string recovered = CombatPresentationSetup.CheckRecovered();
        Check(recovered.StartsWith("PASS"), recovered);
        await Wait(() => player.Animator.GetCurrentAnimatorStateInfo(0).IsName("Idle"), "Animator Idle evaluation", 1000);
        return models[index] + " frontend→map→battle/model/Animator/reserve/impact/fit/recovery PASS\n" + reserve + framing + recovered;
    }

    // 실제 TurnManager 경로로 3종을 배치하고 기존 규칙과 슬롯을 재사용한다.
    public static async Task<string> RunEnemyTurn()
    {
        var stage = UnityEngine.Object.FindAnyObjectByType<StageManager>();
        var turns = stage.turns;
        var director = turns.presentation;
        var battle = turns.battle;
        await Wait(() => turns.hand.CanUseCards(), "player input");
        battle.Health = battle.MaxHealth;
        battle.Block = 50;
        MonsterKind[] kinds = { MonsterKind.PairHand, MonsterKind.SignHolder, MonsterKind.Clown };
        var monsters = battle.enemies.OfType<BattleMonster>().ToArray();
        for (int i = 0; i < 3; i++) monsters[i].SetupKind(kinds[i], battle.monsterStats);
        // 테스트 동기화: 고정 지연 대신 각 슬롯의 3D 모델이 새 life/kind로 생성될 때까지(최대 10초) 기다린다.
        await Wait(() => monsters.All(m =>
        {
            var a = director.world.FindActor(m);
            return a != null && a.Life == m.life && a.Kind == (int)m.kind;
        }), "fixture actors synced", 10000);
        Check(director.world.FindActor(monsters[0]).name.Contains("PairHand"), "pair model");
        Check(director.world.FindActor(monsters[1]).name.Contains("SignHolder"), "sign model");
        Check(director.world.FindActor(monsters[2]).name.Contains("Clown"), "clown model");
        foreach (var monster in monsters)
        {
            var animator = director.world.FindActor(monster).Animator;
            Check(animator != null && animator.runtimeAnimatorController != null, "monster controller " + monster.kind);
            Check(animator.HasState(0, Animator.StringToHash("Attack")) && animator.HasState(0, Animator.StringToHash("Hit")), "monster states " + monster.kind);
        }
        int before = director.EnemyWindupCount;
        var animated = new System.Collections.Generic.HashSet<MonsterKind>();
        turns.RequestEndPlayerTurn();
        await Wait(() => turns.hand.CurrentTurn == BattleTurn.Monster, "monster turn begins");
        await Wait(() =>
        {
            foreach (var monster in monsters)
            {
                var actor = director.world.FindActor(monster);
                if (actor != null && actor.Animator.GetCurrentAnimatorStateInfo(0).IsName("Attack")) animated.Add(monster.kind);
            }
            return turns.hand.CurrentTurn == BattleTurn.Player && turns.hand.CanUseCards();
        }, "monster turn recovery", 15000);
        string result = CombatPresentationSetup.CheckEnemyWindup();
        Check(director.EnemyWindupCount >= before + 2, "pair and clown windup; support stays non-attack");
        Check(result.StartsWith("PASS"), result);
        Check(animated.Contains(MonsterKind.PairHand) && animated.Contains(MonsterKind.Clown), "actual monster Attack states");
        Check(!animated.Contains(MonsterKind.SignHolder), "support does not play Attack");
        Check(monsters[0].patternIndex == 1 && monsters[1].patternIndex == 1 && monsters[2].patternIndex == 1, "each actor Act exactly once");
        return "three monster models / actual TurnManager / windup / one Act each PASS\n" + result;
    }
}
