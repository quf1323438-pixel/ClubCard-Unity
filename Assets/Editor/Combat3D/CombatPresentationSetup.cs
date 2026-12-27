using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

// 3D 전투 연출 설치·검사 도구(combat-presentation 소유). 실행은 PM 단독(Editor/MCP).
// Build(): 현재 활성 씬(Test)에 카메라 리그·RawImage·Dim·ImpactLayer·WorldView·Director를 만들고 참조를 연결한다.
//          씬은 저장하지 않는다(dirty 표시만). 다시 실행하면 이전 설치물을 지우고 새로 만든다.
// Check*(): Play 중 "연출 on" 검사. 대기는 호출 측에서 한다. 회귀 "연출 off"는 CombatPresentationDirector.GlobalDisable=true.
public static class CombatPresentationSetup
{
    const string RootName = "Combat3D";
    const string RigName = "Combat3D Rig";
    const string ViewName = "World3DView";
    const string DimName = "CloseupDim";
    const string ImpactName = "ImpactLayer";
    const string PlayerDir = "Assets/Art/Combat3D/Generated/Players/";
    const string MonsterDir = "Assets/Art/Combat3D/Generated/Monsters/";
    static readonly Vector3 WorldOrigin = new Vector3(1000, 0, 1000);

    [MenuItem("Tools/Combat3D/Install Presentation (Test scene)")]
    public static string Build()
    {
        const string undo = "Install Combat3D Presentation";
        var log = new System.Text.StringBuilder();
        StageManager sm = Object.FindAnyObjectByType<StageManager>(FindObjectsInactive.Include);
        BattleStageView stage = Object.FindAnyObjectByType<BattleStageView>(FindObjectsInactive.Include);
        TurnManager turns = Object.FindAnyObjectByType<TurnManager>(FindObjectsInactive.Include);
        if (sm == null || stage == null || turns == null) throw new System.Exception("StageManager/BattleStageView/TurnManager가 없습니다. Test 씬에서 실행하세요.");
        if (stage.stageFull == null) throw new System.Exception("BattleStageView.stageFull 없음(Build Battle Stage 먼저).");
        HandManager hand = turns.hand;
        BattleContext battle = turns.battle;
        CardEffectResolver effects = battle.GetComponent<CardEffectResolver>();
        Transform battleView = sm.battleView.transform;
        RectTransform stageRoot = (RectTransform)stage.transform;

        // ── 이전 설치물 제거 ──
        Remove(battleView.Find(RootName), undo);
        foreach (var go in stage.gameObject.scene.GetRootGameObjects()) if (go.name == RigName) Undo.DestroyObjectImmediate(go);
        Remove(stageRoot.Find(ViewName), undo);
        Remove(stageRoot.Find(DimName), undo);
        Remove(battleView.Find(ImpactName), undo);

        // ── 3D 리그(씬 루트, Main Camera 시야 밖) ──
        var rig = new GameObject(RigName);
        Undo.RegisterCreatedObjectUndo(rig, undo);
        rig.transform.position = WorldOrigin;
        var camGo = new GameObject("Combat3D Camera");
        camGo.transform.SetParent(rig.transform, false);
        Camera cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0, 0, 0, 0);
        cam.nearClipPlane = 0.1f;
        cam.farClipPlane = 100f;
        cam.enabled = false; // CombatWorldView.OnEnable이 RT 연결 후 켠다
        bool hasDirectional = false;
        foreach (Light l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (l.type == LightType.Directional) hasDirectional = true;
        if (!hasDirectional)
        {
            var lightGo = new GameObject("Combat3D Key Light");
            lightGo.transform.SetParent(rig.transform, false);
            lightGo.transform.localRotation = Quaternion.Euler(40, -30, 0);
            Light light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.2f;
            log.AppendLine("Directional Light 없음 → Combat3D Key Light 추가");
        }

        // ── UI: Dim(StageFull 위) · World3DView(StageRoot 맨 위=RingLayer 위, 표찰·HUD 아래) ──
        Image dim = NewUi<Image>(DimName, stageRoot, undo);
        Stretch(dim.rectTransform);
        dim.color = new Color(0, 0, 0, 0);
        dim.raycastTarget = false;
        dim.transform.SetSiblingIndex(stage.stageFull.transform.GetSiblingIndex() + 1);
        dim.gameObject.SetActive(false);

        RawImage view = NewUi<RawImage>(ViewName, stageRoot, undo);
        Stretch(view.rectTransform);
        view.raycastTarget = false;
        view.color = Color.white;
        view.transform.SetAsLastSibling();
        view.gameObject.SetActive(false); // WorldView.OnEnable이 RT 연결 후 켠다

        // ── 임시 피해 숫자 레이어: 표찰 레이어 바로 위(표찰 숨김과 무관), raycast 없음 ──
        var impactGo = new GameObject(ImpactName, typeof(RectTransform), typeof(CanvasGroup));
        Undo.RegisterCreatedObjectUndo(impactGo, undo);
        RectTransform impact = (RectTransform)impactGo.transform;
        impact.SetParent(battleView, false);
        Stretch(impact);
        CanvasGroup ig = impactGo.GetComponent<CanvasGroup>();
        ig.blocksRaycasts = false; ig.interactable = false;
        if (stage.plateLayer != null && stage.plateLayer.parent == battleView) impact.SetSiblingIndex(stage.plateLayer.GetSiblingIndex() + 1);

        // ── 컴포넌트(전투 화면과 함께 켜지고 꺼짐) ──
        var root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, undo);
        root.transform.SetParent(battleView, false);
        root.SetActive(false); // 참조를 다 채운 뒤 켠다(OnEnable 순서 보장)
        CombatWorldView world = root.AddComponent<CombatWorldView>();
        world.stage = stage;
        world.hand = hand;
        world.worldCamera = cam;
        world.worldImage = view;
        world.worldRoot = rig.transform;
        world.playerArt = Object.FindAnyObjectByType<PlayerArtView>(FindObjectsInactive.Include);
        world.monsterArts.AddRange(Object.FindObjectsByType<MonsterArtView>(FindObjectsInactive.Include, FindObjectsSortMode.None));
        world.warriorPrefab = Load(PlayerDir + "Warrior.prefab", log);
        world.magePrefab = Load(PlayerDir + "Mage.prefab", log);
        world.archerPrefab = Load(PlayerDir + "Archer.prefab", log);
        world.pairHandPrefab = Load(MonsterDir + "PairHand.prefab", log);
        world.signHolderPrefab = Load(MonsterDir + "SignHolder.prefab", log);
        world.clownPrefab = Load(MonsterDir + "Clown.prefab", log);

        CombatPresentationDirector director = root.AddComponent<CombatPresentationDirector>();
        director.world = world;
        director.stage = stage;
        director.hand = hand;
        director.battle = battle;
        director.effects = effects;
        director.closeupDim = dim;
        director.impactLayer = impact;
        director.impactFont = AssetDatabase.LoadAssetAtPath<TMPro.TMP_FontAsset>("Assets/Figma/Fonts/KoreanFallbackFull.asset");

        Undo.RecordObject(turns, undo);
        turns.presentation = director;
        EditorUtility.SetDirty(turns);
        root.SetActive(true);
        // battleView가 비활성이면 실제 OnEnable은 전투 화면이 켜질 때.

        EditorSceneManager.MarkSceneDirty(stage.gameObject.scene);
        log.Insert(0, "Combat3D 연출 설치 완료(씬 저장 안 함). Rig=" + WorldOrigin + ", 2D 원화는 실행 중 alpha 0 숨김.\n");
        string result = log.ToString();
        Debug.Log(result);
        return result;
    }

    static GameObject Load(string path, System.Text.StringBuilder log)
    {
        GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (go == null) log.AppendLine("[WARN] prefab 없음: " + path + " → 해당 개체는 2D 원화 유지");
        else if (go.GetComponentInChildren<Animator>(true) == null) log.AppendLine("[WARN] Animator 없음: " + path);
        return go;
    }

    static void Remove(Transform t, string undo)
    {
        if (t != null) Undo.DestroyObjectImmediate(t.gameObject);
    }

    static T NewUi<T>(string name, Transform parent, string undo) where T : Component
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(T));
        Undo.RegisterCreatedObjectUndo(go, undo);
        go.transform.SetParent(parent, false);
        return go.GetComponent<T>();
    }

    static void Stretch(RectTransform r)
    {
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.pivot = new Vector2(0.5f, 0.5f);
        r.offsetMin = r.offsetMax = Vector2.zero;
        r.localScale = Vector3.one;
    }

    // ── Play 검사(연출 on). 반환 문자열 PASS/FAIL. ──

    static CombatPresentationDirector Director()
    {
        return Object.FindAnyObjectByType<CombatPresentationDirector>();
    }

    static int lastMana, lastHand, lastDiscard, lastExhaust, lastCommits, lastCost;
    static float lastHp;
    static CardTarget lastTarget;

    // 1) 대표 공격 예약 직후(타격 전): HP/마나/손패/더미 불변, 예약·Busy·입력 잠금, 규칙 게이트 열림(F1).
    //    doubleImpact=true면 AttackImpact 이벤트를 즉시 2번 강제로 보낸다(타이머 fallback과 합쳐도 확정 1회여야 함).
    public static string CheckRepresentativeStart(bool doubleImpact = false) { return CheckReservedStart(null, -1, doubleImpact); }

    // cardId/targetSlot 지정판. 세 직업 재현: 직업 시작 후 d.GiveTestCard(id) → CheckReservedStart(id, slot).
    public static string CheckReservedStart(string cardId, int targetSlot, bool doubleImpact)
    {
        if (!Application.isPlaying) return "FAIL: Play 중이 아님";
        CombatPresentationDirector d = Director();
        if (d == null) return "FAIL: Director 없음";
        CombatPresentationDirector.GlobalDisable = false;
        BattleContext b = d.battle;
        Deck deck = Object.FindAnyObjectByType<CardDatabase>().CurrentDeck;
        lastMana = b.Mana; lastHand = deck.handCards.Count; lastDiscard = deck.discardPile.Count; lastExhaust = deck.exhaustPile.Count;
        lastCommits = d.CommitCount;
        lastTarget = null;
        if (targetSlot >= 0 && targetSlot < b.enemies.Count) lastTarget = b.enemies[targetSlot];
        for (int i = 0; i < b.enemies.Count && lastTarget == null; i++) if (b.enemies[i] != null && b.enemies[i].IsAvailable()) lastTarget = b.enemies[i];
        lastHp = lastTarget != null ? lastTarget.Health + lastTarget.Block : 0;
        string r = d.PlayRepresentativeAttack(cardId, targetSlot);
        if (!r.StartsWith("OK 예약")) return "FAIL: " + r;
        lastCost = d.LastReservedCost;
        var s = new System.Text.StringBuilder(r + "\n");
        bool ok = true;
        ok &= Check(s, b.Mana == lastMana, "타격 전 마나 불변(" + b.Mana + ")");
        ok &= Check(s, deck.handCards.Count == lastHand, "타격 전 손패 불변");
        ok &= Check(s, deck.discardPile.Count == lastDiscard && deck.exhaustPile.Count == lastExhaust, "타격 전 더미 불변");
        ok &= Check(s, Mathf.Approximately(lastTarget.Health + lastTarget.Block, lastHp), "타격 전 대상 HP/방어 불변");
        ok &= Check(s, d.HasPendingCard && d.IsBusy && d.InCloseup, "예약+Busy+클로즈업");
        ok &= Check(s, !d.hand.CanUseCards() && d.hand.RulesAllowCardUse(), "입력 잠금 / 규칙 게이트 열림(F1)");
        ok &= Check(s, d.PlayRepresentativeAttack().StartsWith("FAIL"), "예약 중 추가 카드 사용 거절");
        if (doubleImpact) ok &= Check(s, d.SimulateImpactEvents(2) == 2, "AttackImpact 이벤트 2회 강제 전송");
        return (ok ? "PASS\n" : "FAIL\n") + s;
    }

    // 2) 연출 종료 뒤(unscaled 약 1.2초 대기 후 호출): 타격 시점에 정확히 1회 확정 + 화면 복구.
    public static string CheckRecovered()
    {
        CombatPresentationDirector d = Director();
        if (d == null) return "FAIL: Director 없음";
        BattleContext b = d.battle;
        Deck deck = Object.FindAnyObjectByType<CardDatabase>().CurrentDeck;
        var s = new System.Text.StringBuilder(d.LastCommitResult + "\n");
        bool ok = true;
        ok &= Check(s, d.CommitCount == lastCommits + 1, "확정 정확히 1회(" + (d.CommitCount - lastCommits) + ")");
        ok &= Check(s, d.LastCommitManaDelta == lastCost && b.Mana == lastMana - lastCost, "비용 1회(" + lastCost + ")");
        ok &= Check(s, deck.discardPile.Count + deck.exhaustPile.Count == lastDiscard + lastExhaust + 1, "버림/소멸 +1");
        ok &= Check(s, deck.handCards.Count == lastHand - 1, "손패 -1");
        if (lastTarget != null) ok &= Check(s, lastTarget.Health + lastTarget.Block < lastHp, "대상 피해 반영");
        ok &= Check(s, !d.IsBusy && !d.InCloseup && !d.HasPendingCard, "Busy/예약 해제");
        ok &= Check(s, d.stage == null || !d.stage.PresentationLocked, "연출 잠금 해제");
        ok &= Check(s, Mathf.Approximately(Time.timeScale, 1f), "timeScale 1");
        ok &= Check(s, d.stage == null || d.stage.plateGroup == null || d.stage.plateGroup.alpha > 0.99f, "표찰 복구");
        Camera cam = d.world != null ? d.world.Camera : null;
        ok &= Check(s, cam != null && (cam.transform.position - d.world.BaseWorldPosition).sqrMagnitude < 1e-4f && Mathf.Abs(cam.fieldOfView - d.world.baseFov) < 0.01f, "카메라 기준 자세");
        ok &= Check(s, d.hand.CurrentTurn != BattleTurn.Player || d.hand.CanUseCards() || d.hand.IsDrawing, "플레이어 입력 복구");
        return (ok ? "PASS\n" : "FAIL\n") + s;
    }

    // 2b) 예약 중 취소: 미확정이면 카드·비용·HP 그대로.
    public static string CheckCancelBeforeImpact()
    {
        CombatPresentationDirector d = Director();
        if (d == null) return "FAIL: Director 없음";
        string start = CheckRepresentativeStart(false);
        if (!start.StartsWith("PASS")) return "SKIP/FAIL 시작: " + start;
        CombatPresentationDirector.CancelAll();
        BattleContext b = d.battle;
        Deck deck = Object.FindAnyObjectByType<CardDatabase>().CurrentDeck;
        var s = new System.Text.StringBuilder();
        bool ok = true;
        ok &= Check(s, d.CommitCount == lastCommits, "확정 없음");
        ok &= Check(s, b.Mana == lastMana && deck.handCards.Count == lastHand && deck.discardPile.Count == lastDiscard, "카드·비용 유지");
        ok &= Check(s, Mathf.Approximately(lastTarget.Health + lastTarget.Block, lastHp), "피해 없음");
        ok &= Check(s, !d.IsBusy && !d.HasPendingCard && !d.stage.PresentationLocked && d.hand.CanUseCards(), "잠금 해제·입력 복구");
        return (ok ? "PASS\n" : "FAIL\n") + s;
    }

    // 3) 비상 취소: 연출 중 CancelAll → 즉시 전부 복구.
    public static string CheckCancelRecovery()
    {
        CombatPresentationDirector d = Director();
        if (d == null) return "FAIL: Director 없음";
        string r = d.PlayRepresentativeAttack();
        if (!r.StartsWith("OK")) return "SKIP: " + r;
        if (!d.InCloseup) return "SKIP: 클로즈업이 시작되지 않음(" + d.LastPresentation + ")";
        CombatPresentationDirector.CancelAll();
        return CheckRecoveredCore(d, "CancelAll");
    }

    static string CheckRecoveredCore(CombatPresentationDirector d, string label)
    {
        var s = new System.Text.StringBuilder(label + "\n");
        bool ok = true;
        ok &= Check(s, !d.IsBusy && !d.InCloseup, "Busy 해제");
        ok &= Check(s, !d.stage.PresentationLocked, "잠금 해제");
        ok &= Check(s, Mathf.Approximately(Time.timeScale, 1f), "timeScale 1");
        ok &= Check(s, d.hand.CanUseCards() || d.hand.IsDrawing || d.hand.CurrentTurn != BattleTurn.Player, "입력 복구");
        return (ok ? "PASS\n" : "FAIL\n") + s;
    }

    // 4) F1: 연출 잠금 중에도 규칙상 턴 종료 요청은 받아들여지고, 실제 진행은 Busy 해제 뒤.
    public static string CheckF1Split()
    {
        CombatPresentationDirector d = Director();
        if (d == null) return "FAIL: Director 없음";
        TurnManager t = Object.FindAnyObjectByType<TurnManager>();
        if (!d.hand.CanUseCards()) return "SKIP: 플레이어 턴 아님";
        d.stage.SetPresentationLock(true);
        // HUD 구독이 InputBlocked를 동기 반영한다.
        bool inputBlocked = !d.hand.CanUseCards();
        bool rulesOpen = d.hand.RulesAllowCardUse();
        d.stage.SetPresentationLock(false);
        var s = new System.Text.StringBuilder();
        bool ok = Check(s, inputBlocked, "잠금 중 입력 차단");
        ok &= Check(s, rulesOpen, "잠금 중 규칙 게이트 열림");
        ok &= Check(s, t.presentation == d, "TurnManager.presentation 연결");
        return (ok ? "PASS\n" : "FAIL\n") + s;
    }

    // 4b) 클로즈업 프레이밍: 예약 후 줌인 완료(unscaled 0.2초 이후, 타격 전)에 호출.
    //     공격자(시작+전진)·대상 bounds 합집합의 실제 viewport 범위가 안전 범위(기본 x .12~.88, y .20~.75) 안인지.
    public static string CheckCloseupFraming()
    {
        CombatPresentationDirector d = Director();
        if (d == null) return "FAIL: Director 없음";
        Rect v = d.LastCloseupViewport, safe = d.closeupSafeViewport;
        const float eps = 0.005f;
        var s = new System.Text.StringBuilder("viewport x " + v.xMin.ToString("0.000") + "~" + v.xMax.ToString("0.000") +
            ", y " + v.yMin.ToString("0.000") + "~" + v.yMax.ToString("0.000") + " / safe x " + safe.xMin + "~" + safe.xMax + ", y " + safe.yMin + "~" + safe.yMax + "\n");
        bool ok = Check(s, d.InCloseup, "클로즈업 중(줌인 이후 호출)");
        ok &= Check(s, d.LastCloseupFitted, "fit 해 존재");
        ok &= Check(s, v.xMin >= safe.xMin - eps && v.xMax <= safe.xMax + eps && v.yMin >= safe.yMin - eps && v.yMax <= safe.yMax + eps, "합집합 bounds가 안전 범위 안");
        return (ok ? "PASS\n" : "FAIL\n") + s;
    }

    // 5) 몬스터 windup: 적 턴이 끝난 뒤 호출. 타격 시점 전 플레이어 HP/방어 변화(위반) 0이어야 한다.
    public static string CheckEnemyWindup()
    {
        CombatPresentationDirector d = Director();
        if (d == null) return "FAIL: Director 없음";
        var s = new System.Text.StringBuilder(d.LastWindupLog + "\n");
        bool ok = Check(s, d.EnemyWindupCount > 0, "windup 발생 " + d.EnemyWindupCount + "회");
        ok &= Check(s, d.WindupViolations == 0, "타격 전 규칙 적용 위반 " + d.WindupViolations + "회");
        ok &= Check(s, !d.IsBusy && !d.WindupPending && Mathf.Approximately(Time.timeScale, 1f), "복구");
        return (ok ? "PASS\n" : "FAIL\n") + s;
    }

    // 6) M1 타이밍 예산: 직업별 클로즈업·몬스터·짧은 표시 예상 길이 + 여유가 상한 이내인지(Play 불필요).
    public static string CheckTimingBudget()
    {
        CombatPresentationDirector d = Object.FindAnyObjectByType<CombatPresentationDirector>(FindObjectsInactive.Include);
        if (d == null) return "FAIL: Director 없음";
        string r = d.TimingReport();
        return (r.Contains("초과") ? "FAIL\n" : "PASS\n") + r;
    }

    // 7) M3 손패 자체 게이트: 예약 직후 HUD와 무관하게 CardUseHeld가 입력을 막고 규칙 게이트는 열림.
    //    (HUD를 끈 상태 시험은 PM이 BattleHudView 비활성 후 CheckReservedStart → 이 검사)
    public static string CheckHandGate()
    {
        CombatPresentationDirector d = Director();
        if (d == null) return "FAIL: Director 없음";
        var s = new System.Text.StringBuilder();
        bool ok = Check(s, d.hand.CardUseHeld != null, "CardUseHeld 연결");
        ok &= Check(s, d.CardInputHeld() == (d.HasPendingCard || d.InCloseup || d.WindupPending), "게이트 = 예약/클로즈업/windup");
        if (d.CardInputHeld()) ok &= Check(s, !d.hand.CanUseCards() && d.hand.RulesAllowCardUse(), "입력 차단 / 규칙 게이트 열림");
        return (ok ? "PASS\n" : "FAIL\n") + s;
    }

    static bool Check(System.Text.StringBuilder s, bool condition, string label)
    {
        s.AppendLine((condition ? "  ok   " : "  FAIL ") + label);
        return condition;
    }
}
