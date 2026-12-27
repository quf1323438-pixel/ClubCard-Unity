using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;

// PM의 실제 Test Play 검증/촬영 도구. runtime fixture는 저장하지 않는다.
// 피해/RNG/Act를 직접 호출하지 않고 실제 드래그/턴 종료 입력을 사용한다.
public static class BidirectionalCombatChecks
{
    public static int FrameIntervalMs = 50;
    public static async Task<string> RecordPlayer(string id, string folder, int frames = 45)
    {
        var d = UnityEngine.Object.FindAnyObjectByType<CombatPresentationDirector>();
        await StageLightingChecks.Wait(() => d.hand.CanUseCards(), "record player ready");
        foreach (var m in d.battle.enemies.OfType<BattleMonster>()) if (m.IsAvailable()) { m.health = m.maxHealth = 200; m.block = 0; }
        d.battle.Mana = 8;
        var old = d.effects.database.CurrentDeck.handCards.ToArray();
        d.GiveTestCard(id);
        await StageLightingChecks.Wait(() => d.hand.FindHandCard(c => c.cardId == id && !old.Contains(c)) != null, "new record card");
        var card = d.hand.FindHandCard(c => c.cardId == id && !old.Contains(c));
        var target = d.battle.enemies.OfType<BattleMonster>().First(m => m.IsAvailable());
        var deck = d.effects.database.CurrentDeck;
        int commit = d.CommitCount, mana = d.battle.Mana, count = deck.handCards.Count;
        int cost = d.effects.GetCost(card.card);
        float hp = target.Health;
        Directory.CreateDirectory(folder);
        ScreenCapture.CaptureScreenshot(Path.Combine(folder, "before.png"));
        await Task.Delay(100);
        Drag(card, target, d);
        if (!d.HasPendingCard || target.Health != hp || d.battle.Mana != mana || deck.handCards.Count != count)
            throw new Exception("reservation missing or early rule mutation");
        string capture = await Frames(folder, frames, d);
        await StageLightingChecks.Wait(() => !d.IsBusy && d.hand.CanUseCards(), "player recovered", 16000);
        bool once = d.CommitCount == commit + 1 && d.battle.Mana == mana - cost && deck.handCards.Count == count - 1;
        bool home = Home(d);
        string result = "actual CardDrag/CardDrop " + id + " once=" + once + " home=" + home + "\n" + d.CheckTimelineOrder() + "\n" + d.MotionReport(d.world.PlayerActor()) + "\n" + capture;
        File.WriteAllText(Path.Combine(folder, "result.txt"), result);
        if (!once || !home) throw new Exception(result);
        return result;
    }

    public static async Task<string> RecordEnemy(string folder, int frames = 100)
    {
        var s = UnityEngine.Object.FindAnyObjectByType<StageManager>(); var d = s.turns.presentation;
        await StageLightingChecks.Wait(() => d.hand.CanUseCards(), "record enemy ready");
        // 生存用fixture。通常のRequestEndPlayerTurn→TurnManager→Actを実行。
        d.battle.Health = d.battle.MaxHealth; d.battle.Block = 0;
        int before = d.EnemyWindupCount, violations = d.WindupViolations, turn = s.turns.TurnNumber;
        Directory.CreateDirectory(folder);
        ScreenCapture.CaptureScreenshot(Path.Combine(folder, "before.png")); await Task.Delay(100);
        s.turns.RequestEndPlayerTurn();
        string capture = await Frames(folder, frames, d);
        await StageLightingChecks.Wait(() => s.turns.TurnNumber > turn && d.hand.CanUseCards(), "enemy recovered", 20000);
        bool ok = d.EnemyWindupCount > before && d.WindupViolations == violations && Home(d);
        string result = "actual TurnManager enemy closeup=" + (d.EnemyWindupCount - before) + " earlyDamageViolations=" + (d.WindupViolations - violations) + " home=" + Home(d) + "\n" + d.LastWindupLog + "\n" + capture;
        File.WriteAllText(Path.Combine(folder, "result.txt"), result);
        if (!ok) throw new Exception(result);
        return result;
    }

    static bool Home(CombatPresentationDirector d)
    {
        var c = d.world.Camera;
        bool actors = true;
        d.world.ForEachActor(a => { if (a.Offset.sqrMagnitude > .0001f || a.PosePaused || (a.Animator != null && Mathf.Abs(a.Animator.speed - 1) > .001f)) actors = false; });
        return actors && Vector3.Distance(c.transform.position, d.world.BaseWorldPosition) < .001f && Quaternion.Angle(c.transform.rotation, d.world.BaseWorldRotation) < .05f && Mathf.Abs(c.fieldOfView - d.world.BaseFov) < .001f && Time.timeScale == 1 && !d.HasPendingCard && !d.stage.PresentationLocked;
    }

    static async Task<string> Frames(string folder, int count, CombatPresentationDirector d)
    {
        var times = new List<string>();
        var meta = new List<string> { "frame,time,closeup,busy,commit,HP,mana,FOV,cameraPosition,attackerState,VFX" };
        float start = Time.unscaledTime;
        for (int i = 0; i < count; i++)
        {
            ScreenCapture.CaptureScreenshot(Path.Combine(folder, "frame_" + i.ToString("000") + ".png"));
            float t = Time.unscaledTime - start;
            times.Add(i + "," + t.ToString("F4", System.Globalization.CultureInfo.InvariantCulture));
            var a = d.world.PlayerActor();
            string state = a != null && a.Animator != null ? a.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime.ToString("F3") : "none";
            meta.Add(i + "," + t.ToString("F4") + "," + d.InCloseup + "," + d.IsBusy + "," + d.CommitCount + "," + d.battle.Health + "," + d.battle.Mana + "," + d.world.Camera.fieldOfView.ToString("F2") + ",\"" + d.world.Camera.transform.position.ToString("F3") + "\"," + state + "," + (d.impactEffects != null ? d.impactEffects.EffectCount : 0));
            await Task.Delay(FrameIntervalMs);
        }
        File.WriteAllLines(Path.Combine(folder, "times.csv"), times);
        File.WriteAllLines(Path.Combine(folder, "states.csv"), meta);
        return count + " normal-time GameView frames; silent video can be encoded from times.csv";
    }

    static void Drag(CardView card, BattleMonster target, CombatPresentationDirector d)
    {
        var es = EventSystem.current;
        var body = d.world.FindActor(target).WorldBounds(); var cam = d.world.Camera;
        Vector2 drop = Vector2.zero; GameObject hit = null;
        for (int iy = 1; iy <= 3 && hit == null; iy++) for (int ix = 1; ix <= 3 && hit == null; ix++)
        {
            var w = body.min + Vector3.Scale(body.size, new Vector3(ix / 4f, iy / 4f, .5f));
            Vector2 p = cam.WorldToScreenPoint(w);
            var results = new List<RaycastResult>(); es.RaycastAll(new PointerEventData(es) { position = p }, results);
            if (results.Count > 0 && results[0].gameObject.GetComponentInParent<CardTarget>() == target) { drop = p; hit = results[0].gameObject; }
        }
        if (hit == null) throw new Exception("visible target raycast point missing");
        var e = new PointerEventData(es) { button = PointerEventData.InputButton.Left, position = card.transform.position, pressPosition = card.transform.position, pointerDrag = card.gameObject };
        ExecuteEvents.Execute(card.gameObject, e, ExecuteEvents.pointerDownHandler);
        ExecuteEvents.Execute(card.gameObject, e, ExecuteEvents.beginDragHandler);
        if (!card.GetComponent<CardDrag>().IsDragging) throw new Exception("drag rejected");
        e.position = drop; e.dragging = true;
        ExecuteEvents.Execute(card.gameObject, e, ExecuteEvents.dragHandler);
        var hits = new List<RaycastResult>(); es.RaycastAll(e, hits);
        if (hits.Count == 0) throw new Exception("drop raycast empty");
        e.pointerCurrentRaycast = hits[0];
        ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, e, ExecuteEvents.dropHandler);
        if (card != null) ExecuteEvents.Execute(card.gameObject, e, ExecuteEvents.endDragHandler);
    }
}
