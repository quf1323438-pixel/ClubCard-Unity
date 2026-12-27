using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;

// Scene 기반 전투 카드 입력 검증(scene-actors 소유). PM이 Play 중(플레이어 턴, 카드 사용 가능 상태)에 await Run()으로 실행한다.
// 실제 프로덕션 입력 경로를 그대로 탄다: EventSystem.RaycastAll로 맞은 오브젝트 →
//   CardDrag.OnPointerDown/OnBeginDrag/OnDrag(ExecuteEvents) → ExecuteEvents.ExecuteHierarchy(dropHandler)
//   (= BattleView CardDrop.OnDrop, StandaloneInputModule과 같은 호출) → CardDrag.OnEndDrag.
// 수치 fixture(시험용, 기획 변경 아님): 적 HP 200·방어 0, 마나 8. 카드는 Director.GiveTestCard(실제 HandManager 손패 경로)로 임시 지급.
// 201(궁수, 대상 필요) / 202(궁수 광역, 대상 불필요)를 쓴다 → 궁수 전투에서 실행.
// ※ Run 1회 = 새 전투(fresh battle) 1회. 같은 전투에서 반복하면 2번 항목(화면 밖 취소)이 남긴 201과 드로우가 손패에 누적되고,
//    손패가 HandLimit(10)에 차면 HandManager.ReturnCard 규칙대로 지급 카드가 소멸 더미로 간다(손패 미지급). 이 경우 원인 진단과 함께 FAIL.
public static class SceneCombatInputChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("SceneCombatInput: " + message);
    }

    static async Task Wait(Func<bool> condition, string label, int timeout = 12000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeout) throw new Exception("SceneCombatInput timeout: " + label);
            await Task.Delay(25);
        }
    }

    public static async Task<string> Run()
    {
        Check(Application.isPlaying, "Play required");
        var d = UnityEngine.Object.FindAnyObjectByType<CombatPresentationDirector>();
        Check(d != null && d.hand != null && d.battle != null && d.effects != null && d.world != null, "director links");
        Check(d.world.SceneBased, "WorldView SceneBased (sceneRig 연결)");
        EventSystem es = EventSystem.current;
        Check(es != null, "EventSystem");
        HandManager hand = d.hand;
        Camera cam = d.world.Camera;
        Check(cam != null && cam.isActiveAndEnabled && cam.targetTexture == null, "direct battle camera");
        await Wait(() => !CurtainTransition.IsBusyAny && !d.IsBusy && hand.CanUseCards(), "input ready");

        // fixture
        foreach (var m in d.battle.enemies.OfType<BattleMonster>())
            if (m.IsAvailable()) { m.health = 200; m.maxHealth = 200; m.block = 0; }
        d.battle.Mana = 8;
        BattleMonster target = d.battle.enemies.OfType<BattleMonster>().FirstOrDefault(m => m.IsAvailable() && d.world.FindActor(m) != null);
        Check(target != null, "3D 모델이 있는 사용 가능 적");
        var log = new List<string>();

        // 1) 201 → 적 모델 투영점에 drag/drop → 예약 후 정확히 1회 확정·비용·카드 이동
        var deck = d.effects.database.CurrentDeck;
        CardView card = await GiveFresh(d, hand, deck, "201", "step1");
        Vector2 enemyPoint;
        Check(FindTargetPoint(es, cam, d.world.FindActor(target), target, out enemyPoint), "적 모델 투영 영역에서 raycast 유효점");
        int cost = d.effects.GetCost(card.card);
        int mana = d.battle.Mana, handCount = deck.handCards.Count, piles = deck.discardPile.Count + deck.exhaustPile.Count, commits = d.CommitCount;
        float hp = target.health;
        log.Add("step1 enemy point " + enemyPoint.ToString("F0") + " top hit " + PathOf(TopHit(es, enemyPoint)) + " screen " + Screen.width + "x" + Screen.height);
        CardTarget dropped = DragDrop(es, card, enemyPoint);
        Check(dropped == target, "drop target = 투영 적 (" + (dropped != null ? dropped.name : "null") + ")");
        bool reserved = d.HasPendingCard || d.IsBusy;
        await Wait(() => !d.IsBusy && !d.HasPendingCard, "201 commit", 15000);
        Check(d.CommitCount == commits + 1, "201 commit exactly once (" + (d.CommitCount - commits) + ") reservedAfterDrop=" + reserved +
            " mana " + mana + "→" + d.battle.Mana + " hand " + handCount + "→" + deck.handCards.Count +
            " targetHP " + hp + "→" + target.health + " cue=" + d.LastCueResult + " presentation=" + d.LastPresentation);
        Check(d.battle.Mana == mana - cost, "201 cost " + cost + " (mana " + mana + "→" + d.battle.Mana + ")");
        Check(deck.handCards.Count == handCount - 1 && deck.discardPile.Count + deck.exhaustPile.Count == piles + 1, "201 card moved once");
        Check(card == null || !card.gameObject.activeInHierarchy, "201 hand object removed");
        Check(target.health < hp, "201 damaged dropped target");
        await Wait(() => hand.CanUseCards(), "input after 201");
        log.Add("201 drop on projected enemy → 1 commit / cost " + cost + " / card moved PASS");

        // 2) 별도 drag 후 화면 밖에서 놓기 → 아무 변화 없음, 입력 복구
        d.battle.Mana = 8;
        card = await GiveFresh(d, hand, deck, "201", "step2");
        mana = d.battle.Mana; handCount = deck.handCards.Count; piles = deck.discardPile.Count + deck.exhaustPile.Count; commits = d.CommitCount;
        var hps = d.battle.enemies.Select(e => e.Health).ToArray();
        dropped = DragDrop(es, card, new Vector2(-500f, -500f));
        await Task.Delay(150);
        Check(dropped == null && d.CommitCount == commits && d.battle.Mana == mana && deck.handCards.Count == handCount
            && deck.discardPile.Count + deck.exhaustPile.Count == piles && d.battle.enemies.Select(e => e.Health).SequenceEqual(hps), "offscreen release no change");
        Check(card != null && card.gameObject.activeInHierarchy && !card.GetComponent<CardDrag>().IsDragging, "card back in hand, not dragging");
        Check(!d.IsBusy && hand.CanUseCards(), "CanUseCards restored after cancel");
        log.Add("offscreen release → unchanged, CanUseCards restored PASS");

        // 3) 모달 열림 → BeginDrag 거부, 적 위치 raycast가 뒤 적에 닿지 않음
        var hud = UnityEngine.Object.FindAnyObjectByType<BattleHudView>();
        Check(hud != null, "BattleHudView");
        hud.OpenDrawPile();
        await Wait(() => hud.IsModalOpen && !hand.CanUseCards(), "modal opened + input blocked", 1000);
        // 모달 상태 플래그는 OpenDrawPile 즉시 참이 되지만 Canvas 정렬/레이아웃·블로커 활성은 다음 프레임에 반영될 수 있다.
        // 같은 프레임 raycast를 피하려고 최소 2프레임 진행 + Canvas 강제 갱신 뒤 검사한다.
        int modalFrame = Time.frameCount;
        await Wait(() => Time.frameCount >= modalFrame + 2, "modal +2 frames", 2000);
        Canvas.ForceUpdateCanvases();
        log.Add("modal raycast frame " + modalFrame + "→" + Time.frameCount);
        try
        {
            Check(hud.IsModalOpen && !hand.CanUseCards(), "modal blocks input");
            var down = NewEvent(es, CardScreen(card));
            ExecuteEvents.Execute(card.gameObject, down, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(card.gameObject, down, ExecuteEvents.beginDragHandler);
            Check(!card.GetComponent<CardDrag>().IsDragging, "BeginDrag rejected under modal");
            CardTarget selectedBefore = d.battle.SelectedTarget;
            var hit = TopHit(es, enemyPoint);
            Check(hit == null || hit.GetComponentInParent<CardTarget>() == null, "modal covers enemy (top hit " + PathOf(hit) + ", frame " + Time.frameCount + ")");
            // EventSystem은 최상단 hit에만 click을 보낸다 → 최상단이 CardTarget이 아니면 뒤 적 선택 불가(모달 블로커 click 핸들러는 실행하지 않음).
            Check(d.battle.SelectedTarget == selectedBefore, "no selection through modal");
        }
        finally { hud.CloseAllModals(); }
        await Wait(() => !hud.IsModalOpen && hand.CanUseCards(), "modal closed");
        log.Add("modal: BeginDrag rejected / no click-through PASS");

        // 4) 202(대상 불필요) → 적이 없는 무대 지점에 drop → 기존 CardDrop이 null 대상으로 예약·확정
        d.battle.Mana = 8;
        card = await GiveFresh(d, hand, deck, "202", "step4");
        Vector2 emptyPoint;
        string emptyInfo;
        Check(FindEmptyStagePoint(es, cam, d.world, out emptyPoint, out emptyInfo), "빈 무대 지점: " + emptyInfo);
        log.Add("step4 empty point " + emptyPoint.ToString("F0") + " " + emptyInfo);
        cost = d.effects.GetCost(card.card);
        mana = d.battle.Mana; handCount = deck.handCards.Count; piles = deck.discardPile.Count + deck.exhaustPile.Count; commits = d.CommitCount;
        dropped = DragDrop(es, card, emptyPoint);
        Check(dropped == null, "202 drop has no target");
        Check(d.HasPendingCard || d.IsBusy || d.CommitCount == commits + 1, "202 drop reached CardDrop (reserved or used)");
        await Wait(() => !d.IsBusy && !d.HasPendingCard, "202 commit", 15000);
        Check(d.CommitCount == commits + 1, "202 commit exactly once (" + (d.CommitCount - commits) + ")");
        Check(d.battle.Mana == mana - cost && deck.handCards.Count == handCount - 1 && deck.discardPile.Count + deck.exhaustPile.Count == piles + 1, "202 cost/card once");
        await Wait(() => hand.CanUseCards(), "input after 202");
        log.Add("202 empty-stage drop → existing CardDrop reserve → 1 commit PASS");

        return string.Join("\n", log);
    }

    // 지급 직전 손패 정의 집합과 비교해 '이번에 지급된' 카드 객체를 찾는다(이전 Run이 남긴 같은 ID 카드를 집지 않음). 최대 1초 대기.
    // 손패가 한도면 기존 규칙상 소멸 더미로 가므로, 지급 전에 한도를 검사해 원인을 명시한다.
    static async Task<CardView> GiveFresh(CombatPresentationDirector d, HandManager hand, Deck deck, string id, string label)
    {
        int handCount = deck.handCards.Count, exhaust = deck.exhaustPile.Count;
        Check(!CombatRules.HandIsFull(handCount, hand.HandLimit), label + " 손패 " + handCount + "/" + hand.HandLimit +
            " 한도 → 지급 카드가 소멸 더미로 감(규칙). 새 전투에서 Run 1회로 재실행");
        var before = new HashSet<CardDefinition>(deck.handCards);
        string r = d.GiveTestCard(id);
        Check(r.StartsWith("OK"), label + " give " + id + ": " + r);
        CardView view = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (view == null && clock.ElapsedMilliseconds < 1000)
        {
            view = hand.FindHandCard(c => c.cardId == id && !before.Contains(c));
            if (view == null) await Task.Delay(25);
        }
        Check(view != null, label + " " + id + " not in hand after 1s (hand " + handCount + "→" + deck.handCards.Count +
            ", exhaust " + exhaust + "→" + deck.exhaustPile.Count + ", limit " + hand.HandLimit + ")");
        return view;
    }

    static string PathOf(GameObject go)
    {
        if (go == null) return "none";
        string p = go.name;
        for (Transform t = go.transform.parent; t != null; t = t.parent) p = t.name + "/" + p;
        return p;
    }

    // ── 실제 입력 경로 ──
    static PointerEventData NewEvent(EventSystem es, Vector2 position)
    {
        return new PointerEventData(es) { button = PointerEventData.InputButton.Left, position = position, pressPosition = position, pointerId = -1 };
    }

    static Vector2 CardScreen(CardView card)
    {
        Canvas c = card.GetComponentInParent<Canvas>();
        Canvas root = c != null ? c.rootCanvas : null;
        Camera ui = root != null && root.renderMode != RenderMode.ScreenSpaceOverlay ? root.worldCamera : null;
        return RectTransformUtility.WorldToScreenPoint(ui, card.transform.position);
    }

    static GameObject TopHit(EventSystem es, Vector2 screen)
    {
        var results = new List<RaycastResult>();
        es.RaycastAll(NewEvent(es, screen), results);
        return results.Count > 0 ? results[0].gameObject : null;
    }

    // pointerDown → beginDrag → drag → (drop: RaycastAll 최상단에서 ExecuteHierarchy) → endDrag. 드롭 대상(CardTarget)을 돌려준다.
    static CardTarget DragDrop(EventSystem es, CardView card, Vector2 dropScreen)
    {
        GameObject go = card.gameObject;
        Vector2 start = CardScreen(card);
        var e = NewEvent(es, start);
        e.pointerPress = go; e.rawPointerPress = go; e.pointerDrag = go;
        ExecuteEvents.Execute(go, e, ExecuteEvents.pointerDownHandler);
        ExecuteEvents.Execute(go, e, ExecuteEvents.beginDragHandler);
        CardDrag drag = go.GetComponent<CardDrag>();
        Check(drag.IsDragging, "BeginDrag accepted");
        e.dragging = true;
        for (int i = 1; i <= 4; i++)
        {
            e.position = Vector2.Lerp(start, dropScreen, i / 4f);
            ExecuteEvents.Execute(go, e, ExecuteEvents.dragHandler);
        }
        var results = new List<RaycastResult>();
        es.RaycastAll(e, results); // 드래그 중 카드 CanvasGroup.blocksRaycasts=false → 카드 자신은 맞지 않음
        CardTarget target = null;
        if (results.Count > 0)
        {
            e.pointerCurrentRaycast = results[0];
            GameObject hit = results[0].gameObject;
            target = hit.GetComponentInParent<CardTarget>();
            ExecuteEvents.ExecuteHierarchy(hit, e, ExecuteEvents.dropHandler);
        }
        ExecuteEvents.Execute(go, e, ExecuteEvents.endDragHandler);
        return target;
    }

    // 적 모델 bounds 투영 사각형을 격자로 훑어 최상단 hit의 CardTarget이 그 적인 점.
    static bool FindTargetPoint(EventSystem es, Camera cam, CombatActor3D actor, CardTarget target, out Vector2 point)
    {
        point = Vector2.zero;
        if (actor == null) return false;
        Bounds b = actor.WorldBounds();
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        Vector3 c = b.center, ex = b.extents;
        for (int i = 0; i < 8; i++)
        {
            Vector3 s = cam.WorldToScreenPoint(c + new Vector3((i & 1) == 0 ? -ex.x : ex.x, (i & 2) == 0 ? -ex.y : ex.y, (i & 4) == 0 ? -ex.z : ex.z));
            x0 = Mathf.Min(x0, s.x); y0 = Mathf.Min(y0, s.y); x1 = Mathf.Max(x1, s.x); y1 = Mathf.Max(y1, s.y);
        }
        int[] order = { 2, 1, 3 }; // 가운데 먼저. 표찰 위치는 블로커가 맞으므로 자동 제외
        foreach (int iy in order)
            foreach (int ix in order)
            {
                Vector2 p = new Vector2(Mathf.Lerp(x0, x1, ix / 4f), Mathf.Lerp(y0, y1, iy / 4f));
                GameObject hit = TopHit(es, p);
                if (hit != null && hit.GetComponentInParent<CardTarget>() == target) { point = p; return true; }
            }
        return false;
    }

    // 빈 무대 점: 최상단 hit가 정확히 WorldView.sceneObscuringGraphics 중 raycast를 유지한 배경 Graphic(BattleView/Background)이고,
    // 그 hit의 drop 핸들러가 CardDrop인 점. HUD 패널·표찰 블로커도 CardDrop 계층이라 '핸들러=CardDrop'만으로는 부족하므로 배경 자체를 요구.
    static bool FindEmptyStagePoint(EventSystem es, Camera cam, CombatWorldView world, out Vector2 point, out string info)
    {
        point = Vector2.zero;
        var surfaces = new HashSet<GameObject>();
        if (world.sceneObscuringGraphics != null)
            foreach (var g in world.sceneObscuringGraphics)
                if (g != null && g.enabled && g.raycastTarget && g.isActiveAndEnabled) surfaces.Add(g.gameObject);
        if (surfaces.Count == 0) { info = "raycast 유지 배경 Graphic 없음(sceneObscuringGraphics 확인)"; return false; }
        Rect r = cam.pixelRect;
        string lastTop = "none";
        for (int iy = 0; iy < 5; iy++)
            for (int ix = 0; ix < 9; ix++)
            {
                Vector2 p = new Vector2(Mathf.Lerp(r.xMin, r.xMax, 0.1f + ix * 0.1f), Mathf.Lerp(r.yMin, r.yMax, 0.75f - iy * 0.08f));
                GameObject hit = TopHit(es, p);
                if (hit == null) continue;
                lastTop = PathOf(hit);
                if (!surfaces.Contains(hit)) continue;
                GameObject handler = ExecuteEvents.GetEventHandler<IDropHandler>(hit);
                if (handler == null || handler.GetComponent<CardDrop>() == null || hit.GetComponentInParent<CardTarget>() != null) continue;
                point = p;
                info = "top hit=" + PathOf(hit) + " (raycast 배경, alpha " + hit.GetComponent<UnityEngine.UI.Graphic>().canvasRenderer.GetAlpha() +
                    ") → drop handler=" + PathOf(handler);
                return true;
            }
        info = "배경이 최상단인 점 없음(마지막 top hit=" + lastTop + ")";
        return false;
    }
}
