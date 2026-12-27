using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

// PM의 일회성 Play 검증 도구. 현재 테스트 모험의 몬스터/HP를 변경하므로 일반 플레이에서 호출하지 않는다.
public static class CompositionSpotlightChecks
{
    public static async Task<string> NewBattle(int job)
    {
        var s = UnityEngine.Object.FindAnyObjectByType<StageManager>();
        s.StartNewRun((CharacterClass)job);
        await StageLightingChecks.Wait(() => !CurtainTransition.IsBusyAny, "new composition run");
        var room = s.map.rooms.First(r => r.floor == 0 && s.map.CanSelectRoom(r));
        s.map.SelectRoom(room);
        await StageLightingChecks.Wait(() => !CurtainTransition.IsBusyAny && s.turns.hand.CanUseCards(), "new composition battle");
        return s.turns.presentation.world.PlayerActor().name;
    }

    public static async Task<string> Slots(int count, int selected = 0)
    {
        if (!Application.isPlaying || count < 1 || count > 3) throw new Exception("Play, slots 1..3 required");
        var d = UnityEngine.Object.FindAnyObjectByType<CombatPresentationDirector>();
        await StageLightingChecks.Wait(() => d.hand.CanUseCards() && !CurtainTransition.IsBusyAny, "composition ready");
        MonsterKind[] kinds = { MonsterKind.PairHand, MonsterKind.SignHolder, MonsterKind.Clown };
        for (int i = 0; i < d.battle.enemies.Count; i++)
        {
            var m = (BattleMonster)d.battle.enemies[i];
            if (i < count) m.SetupKind(kinds[i], d.battle.monsterStats);
            else m.HideSlot();
        }
        d.battle.SelectedTarget = selected < 0 ? null : d.battle.enemies[Math.Min(selected, count - 1)];
        if (selected >= 0)
        {
            var target = (BattleMonster)d.battle.SelectedTarget;
            await StageLightingChecks.Wait(() => d.world.FindActor(target) != null && d.world.FindActor(target).Life == target.life && !string.IsNullOrEmpty(d.spotlights.SelectedKey), "fixture actor/selection sync");
        }
        await Task.Delay(500);
        return count + " runtime fixture actors, selected " + selected + " / " + SpotlightSetup.Status();
    }

    public static async Task<string> RecordCard(string id, string folder, int frames = 36)
    {
        var d = UnityEngine.Object.FindAnyObjectByType<CombatPresentationDirector>();
        await StageLightingChecks.Wait(() => d.hand.CanUseCards(), "record ready");
        foreach (var m in d.battle.enemies.OfType<BattleMonster>()) if (m.IsAvailable()) { m.health = m.maxHealth = 500; m.block = 0; }
        d.battle.Mana = 8;
        d.GiveTestCard(id);
        await Task.Delay(150);
        Directory.CreateDirectory(folder);
        int before = d.CommitCount;
        string started = d.effects.NeedsTargetNow(d.effects.database.FindCard(id)) ? d.PlayRepresentativeAttack(id) : d.PlayCardById(id);
        if (!started.StartsWith("OK 예약")) throw new Exception(started);
        var times = new System.Collections.Generic.List<string>();
        float start = Time.unscaledTime;
        for (int i = 0; i < frames; i++)
        {
            ScreenCapture.CaptureScreenshot(Path.Combine(folder, "frame_" + i.ToString("000") + ".png"));
            times.Add(i + "," + (Time.unscaledTime - start).ToString("F4", System.Globalization.CultureInfo.InvariantCulture));
            await Task.Delay(100);
        }
        await StageLightingChecks.Wait(() => !d.IsBusy, "record recovered");
        File.WriteAllLines(Path.Combine(folder, "times.csv"), times);
        if (d.CommitCount != before + 1 || !d.CheckTimelineOrder().StartsWith("PASS")) throw new Exception(d.CheckTimelineOrder());
        var cam = d.world.Camera;
        if (Vector3.Distance(cam.transform.position, d.world.BaseWorldPosition) > .001f || Time.timeScale != 1 || d.HasPendingCard)
            throw new Exception("record recovery failed");
        return frames + " normal-speed GameView frames / " + d.CheckTimelineOrder();
    }
}
