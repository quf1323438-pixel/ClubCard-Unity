using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

// PM 실행용. 검증 중 현재 테스트 모험을 바꾼다. 일반 플레이에서 호출하지 않는다.
public static class StageLightingChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("StageLighting: " + message);
    }

    public static async Task Wait(Func<bool> condition, string label, int timeout = 12000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeout) throw new Exception("StageLighting timeout: " + label);
            await Task.Delay(25);
        }
    }

    static async Task Transition(Action action, string label)
    {
        await Wait(() => !CurtainTransition.IsBusyAny, "ready " + label);
        int before = CurtainTransition.SwapCount;
        action();
        Check(CurtainTransition.IsBusyAny, "curtain requested: " + label);
        await Wait(() => !CurtainTransition.IsBusyAny, label);
        Check(CurtainTransition.SwapCount == before + 1, "one covered mutation: " + label);
    }

    // 새 Play의 타이틀에서 호출. 모든 화면 전환을 커튼 ON으로 확인한다.
    public static async Task<string> StartJob(int index)
    {
        Check(Application.isPlaying, "Play required");
        CurtainTransition.GlobalDisable = false;
        CombatPresentationDirector.GlobalDisable = false;
        var ui = UnityEngine.Object.FindAnyObjectByType<FrontendController>();
        Check(ui != null && ui.CurrentScreen == FrontendController.Screen.Title, "fresh title");
        await Transition(ui.OnNewGame, "title→invitation");
        Check(ui.CurrentScreen == FrontendController.Screen.Invitation, "invitation");
        await Transition(ui.OnInvitationContinue, "invitation→jobs");
        ui.SelectJob(index);
        Check(!CurtainTransition.IsBusyAny, "job highlight is not a scene transition");
        int starts = ui.RunsStarted;
        await Transition(() => { ui.ConfirmJob(); ui.ConfirmJob(); }, "confirm→act");
        Check(ui.RunsStarted == starts + 1, "one run after double confirm");
        Check(ui.CurrentScreen == FrontendController.Screen.ActOpening, "act opening");
        await Transition(ui.OnActOpeningContinue, "act→map");
        var stage = ui.stage;
        var room = stage.map.rooms.First(r => r.floor == 0 && stage.map.CanSelectRoom(r));
        await Transition(() => stage.map.SelectRoom(room), "map→battle");
        await Wait(() => stage.turns.hand.CanUseCards(), "draw/input ready");
        var director = stage.turns.presentation;
        var env = director.world.environment;
        Check(env != null && env.IsBuilt, "3D environment built");
        Check(director.spotlights != null && director.spotlights.spotlightsEnabled, "spotlight linked");
        string[] jobs = { "Warrior", "Mage", "Archer" };
        Check(director.world.PlayerActor().name.Contains(jobs[index]), "job model");
        return jobs[index] + " curtain ON title→invitation→jobs→act→map→battle PASS; one swap per transition; double confirm one run; 3D environment+spotlights ready";
    }

    public static async Task<string> Card(string id, bool group)
    {
        var stage = UnityEngine.Object.FindAnyObjectByType<StageManager>();
        var d = stage.turns.presentation;
        await Wait(() => !CurtainTransition.IsBusyAny && d.hand.CanUseCards(), "card ready");
        foreach (var e in d.battle.enemies.OfType<BattleMonster>())
            if (e.IsAvailable()) { e.health = 200; e.maxHealth = 200; e.block = 0; }
        d.battle.Mana = 8;
        d.GiveTestCard(id);
        await Task.Delay(150);
        var deck = d.effects.database.CurrentDeck;
        int mana = d.battle.Mana, cards = deck.handCards.Count, piles = deck.discardPile.Count + deck.exhaustPile.Count;
        int commits = d.CommitCount;
        int burnedFromDraw = id == "309" ? Math.Min(4, deck.drawPile.Count) : 0;
        int burnedFromHand = id == "309" ? Math.Max(0, 4 - deck.drawPile.Count - deck.discardPile.Count) : 0;
        var hp = d.battle.enemies.Select(e => e.Health).ToArray();
        string result = group ? d.PlayCardById(id) : d.PlayRepresentativeAttack(id);
        Check(result.StartsWith("OK 예약"), result);
        Check(d.HasPendingCard && d.IsBusy && !d.hand.CanUseCards(), "reserved input lock");
        Check(d.battle.Mana == mana && deck.handCards.Count == cards, "no early cost/card move");
        Check(d.battle.enemies.Select(e => e.Health).SequenceEqual(hp), "no early damage");
        await Wait(() => !d.IsBusy, "attack recovery");
        Check(d.CommitCount == commits + 1, "one rule commit");
        Check(deck.discardPile.Count + deck.exhaustPile.Count == piles + 1 + burnedFromDraw + burnedFromHand, "one played card move plus explicit 309 burn");
        Check(deck.handCards.Count == cards - 1 - burnedFromHand, "one played hand card plus explicit 309 burn");
        Check(d.battle.Mana == mana - d.LastReservedCost, "one mana payment");
        Check(d.CheckTimelineOrder().StartsWith("PASS"), d.CheckTimelineOrder());
        Check(d.LastCueReadyAt > 0 && !d.LastPrecastSkipped, "positive prelude before attack");
        Check(!d.HasPendingCard && !d.stage.PresentationLocked && Mathf.Approximately(Time.timeScale, 1), "restored");
        return id + " " + (group ? "group" : "single") + " cue→attack→commit exactly once PASS\n" + d.LastTimeline + "\n" + d.LastCueResult;
    }

    public static async Task<string> Waves()
    {
        var s = UnityEngine.Object.FindAnyObjectByType<StageManager>();
        var t = s.turns; var b = t.battle; var e = b.GetComponent<CardEffectResolver>();
        var deck = e.database.CurrentDeck;
        Check(t.hand.SelectedJob == CharacterClass.Warrior, "Waves draw3 fixture requires Warrior; Archer has kill-draw passive");
        Check(t.WaveIndex == 0 && t.WaveCount == 3, "first battle waves");
        b.Health -= 7; float hp = b.Health;
        var card = deck.handCards[0]; deck.handCards.RemoveAt(0); deck.exhaustPile.Add(card); e.momentum = 1;
        for (int wave = 1; wave <= 2; wave++)
        {
            int swaps = CurtainTransition.SwapCount;
            foreach (var target in b.enemies.ToArray()) e.DamageEnemy(target, 9999, true, null, true);
            int expected = wave;
            await Wait(() => t.WaveIndex == expected && !CurtainTransition.IsBusyAny && t.hand.CanUseCards(), "wave " + expected);
            Check(CurtainTransition.SwapCount == swaps + 1, "one curtain per wave");
            Check(b.Health == hp && deck.exhaustPile.Contains(card) && e.momentum == 1, "HP/exhaust/state preserved");
            Check(deck.handCards.Count == 3 && b.maxMana == 3 + wave, "normal next-turn draw/mana");
        }
        var sign = (BattleMonster)b.enemies[1];
        Check(sign.kind == MonsterKind.SignHolder && ((BattleMonster)b.enemies[2]).kind == MonsterKind.Clown, "wave3 composition");
        e.DamageEnemy(b.enemies[0], 9999, true, null, true);
        b.Health = b.MaxHealth; ((BattleMonster)b.enemies[2]).patternIndex = 1;
        int previousTurn = t.TurnNumber;
        t.RequestEndPlayerTurn();
        await Wait(() => t.TurnNumber > previousTurn && t.hand.CanUseCards(), "summon turn", 20000);
        var summoned = (BattleMonster)b.enemies[0];
        Check(summoned.kind == MonsterKind.PairHand && summoned.IsAvailable() && summoned.patternIndex == 0, "new life summon waits");
        foreach (var target in b.enemies.ToArray()) e.DamageEnemy(target, 9999, true, null, true);
        await Wait(() => !t.IsBattleRunning, "victory");
        Check(t.Result == BattleResult.Victory, "third wave victory");
        await Transition(t.ConfirmResult, "victory→map");
        return "curtain ON wave1→2→3; HP/exhaust/momentum preserved; draw3/mana+1; summon new life waits; victory→map PASS";
    }

    public static async Task<string> CancelAttack(string id)
    {
        var d = UnityEngine.Object.FindAnyObjectByType<CombatPresentationDirector>();
        await Wait(() => d.hand.CanUseCards(), "cancel ready");
        d.battle.Mana = 8; d.GiveTestCard(id); await Task.Delay(100);
        var deck = d.effects.database.CurrentDeck;
        int cards = deck.handCards.Count, mana = d.battle.Mana, commits = d.CommitCount;
        var hp = d.battle.enemies.Select(e => e.Health).ToArray();
        Check(d.PlayRepresentativeAttack(id).StartsWith("OK 예약"), "cancel reserved");
        Check(CurtainTransition.Request(d.battle, () => {}, null, "cancel attack probe"), "curtain cancel attack");
        await Wait(() => !CurtainTransition.IsBusyAny && !d.IsBusy, "cancel restores");
        Check(commits == d.CommitCount && mana == d.battle.Mana && cards == deck.handCards.Count, "preimpact cancel no cost/card/commit");
        Check(d.battle.enemies.Select(e => e.Health).SequenceEqual(hp), "preimpact cancel no damage");
        Check(!d.HasPendingCard && !d.stage.PresentationLocked && d.hand.CanUseCards() && Time.timeScale == 1, "cancel unlock");
        return "curtain during prelude cancels card; no damage/cost/card processing; input/time/camera restored PASS";
    }

    public static async Task<string> CoveredOnceAndCancel()
    {
        var owner = UnityEngine.Object.FindAnyObjectByType<StageManager>();
        await Wait(() => !CurtainTransition.IsBusyAny, "curtain ready");
        int calls = 0, finished = 0;
        bool covered = false;
        Check(CurtainTransition.Request(owner, () => { calls++; covered = CurtainTransition.IsFullyClosed; }, ran => finished++, "covered once probe"), "request accepted");
        Check(!CurtainTransition.Request(owner, () => calls++, null, "duplicate probe"), "duplicate rejected");
        await Wait(() => !CurtainTransition.IsBusyAny, "covered once");
        Check(calls == 1 && covered && finished == 1, "covered one swap+one completion");
        Check(CurtainTransition.Request(owner, () => calls++, ran => finished++, "cancel probe"), "cancel request");
        await Task.Delay(100);
        Check(CurtainTransition.Cancel(owner, "PM cancel before swap"), "cancel accepted");
        await Wait(() => !CurtainTransition.IsBusyAny, "cancel recovery");
        Check(calls == 1 && finished == 2 && Mathf.Approximately(Time.timeScale, 1), "canceled mutation not executed");
        return "fully closed mutation exactly once / duplicate rejected / pre-swap cancel no mutation / completion exactly once PASS";
    }
}
