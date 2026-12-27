#if UNITY_EDITOR
using UnityEngine;
using UnityEngine.UI;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using TMPro;
using static MapSceneBuilder;

// 전투 화면에 극장 테마 상단 HUD(BattleHudView)와 HUD 모달을 만드는 편집기 도구.
// - 대표가 실행한다: BattleHudSetup.Build() 또는 메뉴 Tools/Combat/Build Battle HUD. 씬은 저장하지 않는다(Undo 가능).
// - 다시 실행하면 이전 "BattleHud"만 지우고 새로 만든다. 다른 담당의 StageRoot/StagePlates/손패는 건드리지 않는다.
// - 기존 BattleUI의 turnLabel/status(디버그 텍스트)는 지우지 않고 HUD 안의 꺼진 DevPanel로 옮긴다.
// - 기존 턴 종료 버튼과 DragHint는 끈다. BattleUI.endTurnButton은 새 티켓 버튼으로 바꾼다.
// - 원본 자산(docs/handoff/BATTLE_UI_ASSET_MANIFEST.md): 크림 티켓·점선 티켓·금화. 없으면 단색 도형으로 대체한다.
//   마키는 원본이 없어 단색 녹색 + 금테 + 전구 도형으로 만든다.
public static class BattleHudSetup
{
    const string HudName = "BattleHud";
    public const int OverlaySorting = 500;
    public const int ResultSorting = 600;
    const string Undo_ = "Build Battle HUD";
    const string TicketCream = "Assets/Art/BattleUI/Frames/Ticket_Cream_660x168.png";
    const string TicketDashed = "Assets/Art/BattleUI/Frames/Ticket_CreamDashed_360x144.png";
    const string CoinIcon = "Assets/Art/BattleUI/Icons/Coin_Star_66.png";

    static readonly Color Gold = new Color(0.85f, 0.68f, 0.35f);
    static readonly Color GoldText = new Color(1f, 0.87f, 0.61f);
    static readonly Color DarkWood = new Color(0.16f, 0.1f, 0.07f, 0.94f);
    static readonly Color Paper = new Color(0.93f, 0.87f, 0.72f);
    static readonly Color Ink = new Color(0.3f, 0.17f, 0.08f);
    static readonly Color Burgundy = new Color(0.45f, 0.12f, 0.13f);
    static readonly Color Navy = new Color(0.1f, 0.12f, 0.25f);
    static readonly Color Teal = new Color(0.12f, 0.27f, 0.27f);

    static readonly Vector2 TopLeft = new Vector2(0, 1), TopCenter = new Vector2(0.5f, 1), TopRight = new Vector2(1, 1);

    // 씬 재생성 메뉴는 BattleUiSceneSetup의 통합 메뉴 하나만 제공한다.
    public static void Build()
    {
        if (Application.isPlaying) throw new System.Exception("Stop Play first.");
        var stage = Object.FindAnyObjectByType<StageManager>(FindObjectsInactive.Include);
        if (stage == null || stage.turns == null || stage.turns.battle == null || stage.turns.hand == null || stage.turns.ui == null || stage.battleView == null)
            throw new System.Exception("전투가 연결된 Test 씬을 먼저 여세요.");
        TurnManager turns = stage.turns;
        BattleUI ui = turns.ui;
        BattleContext battle = turns.battle;
        HandManager hand = turns.hand;
        Transform battleView = stage.battleView.transform;
        CardEffectResolver effects = battle.GetComponent<CardEffectResolver>();
        if (effects == null) throw new System.Exception("CardEffectResolver가 없습니다.");

        // 이전 HUD 제거. DevPanel로 옮겼던 디버그 텍스트는 먼저 꺼내 보존한다.
        Transform old = battleView.Find(HudName);
        if (old != null)
        {
            RescueDebugText(ui, battleView, old);
            Undo.DestroyObjectImmediate(old.gameObject);
        }

        Sprite cream = LoadSprite(TicketCream, new Vector4(40, 30, 40, 30));
        Sprite dashed = LoadSprite(TicketDashed, new Vector4(30, 30, 30, 30));
        Sprite coin = LoadSprite(CoinIcon, Vector4.zero);
        Sprite knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");

        // ── 루트: 결과 창 바로 아래. 상단 버튼만 raycast를 받는다 ──
        RectTransform root = Rect(HudName, battleView, 0, 0, 1920, 1080);
        StretchFull(root);
        int resultIndex = ui.resultPanel != null && ui.resultPanel.transform.parent == battleView
            ? ui.resultPanel.transform.GetSiblingIndex() : battleView.childCount - 1;
        root.SetSiblingIndex(resultIndex);
        if (ui.resultPanel != null)
        {
            ui.resultPanel.transform.SetAsLastSibling();
            // 형제 순서만으로는 카드 hover Canvas(100)·HUD overlay(500)를 덮지 못한다. 결과 창을 독립 Canvas로 올린다.
            var resultCanvas = ui.resultPanel.GetComponent<Canvas>();
            if (resultCanvas == null) resultCanvas = Undo.AddComponent<Canvas>(ui.resultPanel);
            Undo.RecordObject(resultCanvas, Undo_);
            resultCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            resultCanvas.overrideSorting = true;
            resultCanvas.sortingOrder = ResultSorting;
            if (ui.resultPanel.GetComponent<GraphicRaycaster>() == null) Undo.AddComponent<GraphicRaycaster>(ui.resultPanel);
        }
        var hud = root.gameObject.AddComponent<BattleHudView>();
        var hudGroup = root.gameObject.AddComponent<CanvasGroup>();
        hud.hudGroup = hudGroup;
        hud.turns = turns;
        hud.battle = battle;
        hud.hand = hand;
        hud.database = ui.database;
        hud.effects = effects;
        hud.run = stage.run;
        hud.ui = ui;
        hud.resultCanvas = ui.resultPanel != null ? ui.resultPanel.GetComponent<Canvas>() : null;
        hud.stage = Object.FindAnyObjectByType<BattleStageView>(FindObjectsInactive.Include);

        // ── 상단 막 ──
        var topBar = Image("TopBar", root, 0, -40, 1920, 80, DarkWood);
        Anchor(topBar.rectTransform, TopCenter);
        var topLine = Image("TopBarLine", root, 0, -81, 1920, 3, Gold);
        Anchor(topLine.rectTransform, TopCenter);

        hud.actLabel = Text("ActLabel", root, "제1막", 105, -40, 150, 64, 46);
        Anchor(hud.actLabel.rectTransform, TopLeft);
        hud.actLabel.fontStyle = FontStyles.Bold;
        hud.actLabel.color = GoldText;
        var divider = Image("ActDivider", root, 182, -40, 2, 34, Gold);
        Anchor(divider.rectTransform, TopLeft);
        hud.locationLabel = Text("LocationLabel", root, "폐극장 · 1라운드", 330, -40, 280, 50, 26);
        Anchor(hud.locationLabel.rectTransform, TopLeft);
        hud.locationLabel.color = new Color(0.9f, 0.82f, 0.68f);

        // 마키: 녹색 판 + 금테 + 전구
        var marqueeBorder = Image("TurnMarquee", root, 0, -40, 440, 64, Gold);
        Anchor(marqueeBorder.rectTransform, TopCenter);
        hud.marqueeFrame = Image("Fill", marqueeBorder.transform, 0, 0, 432, 56, new Color(0.12f, 0.25f, 0.2f));
        for (int i = 0; i < 14; i++)
        {
            float x = -200 + i * (400f / 13f);
            Image("Bulb", marqueeBorder.transform, x, 24, 7, 7, new Color(1f, 0.93f, 0.65f), knob);
            Image("Bulb", marqueeBorder.transform, x, -24, 7, 7, new Color(1f, 0.93f, 0.65f), knob);
        }
        hud.turnMarquee = Centered(Text("Label", marqueeBorder.transform, "플레이어 턴 · 1", 0, 0, 380, 44, 30), new Color(1f, 0.95f, 0.82f));
        hud.turnMarquee.fontStyle = FontStyles.Bold;

        // 골드 / 지도 / 설정
        var goldPill = Image("GoldPill", root, -400, -40, 180, 52, Gold);
        Anchor(goldPill.rectTransform, TopRight);
        Image("Fill", goldPill.transform, 0, 0, 176, 48, new Color(0.2f, 0.13f, 0.09f));
        var coinImage = Image("Coin", goldPill.transform, -60, 0, 34, 34, coin != null ? Color.white : Gold, coin != null ? coin : knob);
        coinImage.preserveAspect = true;
        hud.goldLabel = Text("Label", goldPill.transform, "골드  120", 22, 0, 120, 44, 22);
        hud.goldLabel.color = GoldText;
        hud.mapButton = TicketButton("MapButton", root, "지도", -235, -40, 130, 50, cream);
        Anchor((RectTransform)hud.mapButton.transform, TopRight);
        hud.settingsButton = TicketButton("SettingsButton", root, "설정", -90, -40, 130, 50, cream);
        Anchor((RectTransform)hud.settingsButton.transform, TopRight);
        var frontend = Object.FindAnyObjectByType<FrontendController>(FindObjectsInactive.Include);
        hud.settingsPanel = frontend != null ? frontend.settingsPanel : null;

        // ── 무대 소품 ──
        var propTab = Image("PropTab", root, 120, -118, 130, 34, Paper);
        Anchor(propTab.rectTransform, TopLeft);
        Centered(Text("Label", propTab.transform, "무대 소품", 0, 0, 120, 30, 19), Ink).fontStyle = FontStyles.Bold;
        var propBorder = Image("PropBar", root, 330, -182, 510, 96, Gold);
        Anchor(propBorder.rectTransform, TopLeft);
        var propFill = Image("Fill", propBorder.transform, 0, 0, 504, 90, DarkWood);
        hud.propRoot = propFill.rectTransform;
        hud.propEmptyLabel = Centered(Text("Empty", propFill.transform, "보유한 소품 없음", 0, 0, 480, 40, 21), new Color(0.75f, 0.66f, 0.52f));
        // 무대 소품(유물) UI는 현재 사용하지 않아 숨긴다(2026-12-14).
        propTab.gameObject.SetActive(false);
        propBorder.gameObject.SetActive(false);
        // 소품 아이콘 원형: 금테 칸 + 그림(Image) + 대체 글자. 런타임에 보유 수만큼 복제한다.
        var iconBorder = Image("PropIconTemplate", propFill.transform, 0, 0, 76, 76, Gold);
        iconBorder.raycastTarget = true; // 툴팁 hover 수신
        var iconBack = Image("Back", iconBorder.transform, 0, 0, 68, 68, Paper);
        StretchInset(iconBack.rectTransform, 4);
        var iconArt = Image("Art", iconBorder.transform, 0, 0, 68, 68, Color.white); // BattleHudView가 이름 "Art"로 찾는다
        StretchInset(iconArt.rectTransform, 4);
        iconArt.preserveAspect = true;
        var iconText = Centered(Text("Short", iconBorder.transform, "?", 0, 0, 68, 68, 18), Ink);
        StretchInset(iconText.rectTransform, 4);
        iconText.enableAutoSizing = true;
        iconText.fontSizeMin = 10;
        iconText.fontSizeMax = 20;
        hud.propIconTemplate = iconBorder.gameObject;
        iconBorder.gameObject.SetActive(false);

        // ── 마나 · 조명 ──
        var manaBorder = Image("ManaPanel", root, 165, -300, 210, 116, Gold);
        Anchor(manaBorder.rectTransform, TopLeft);
        Image("Fill", manaBorder.transform, 0, 0, 204, 110, Navy);
        Image("Gem", manaBorder.transform, -72, 6, 38, 38, new Color(0.25f, 0.45f, 0.95f), knob);
        Centered(Text("Title", manaBorder.transform, "마나 · 조명", 18, 38, 150, 26, 17), new Color(0.82f, 0.85f, 0.95f));
        hud.manaLabel = Centered(Text("Value", manaBorder.transform, "3 / 3", 18, 4, 150, 46, 36), Color.white);
        hud.manaLabel.fontStyle = FontStyles.Bold;
        hud.manaPipRoot = Rect("Pips", manaBorder.transform, 0, -38, 190, 16);
        hud.manaPipTemplate = Image("PipTemplate", hud.manaPipRoot, 0, 0, 12, 12, Color.white, knob);
        hud.manaPipTemplate.gameObject.SetActive(false);

        // 뽑을 카드 (클릭 → 읽기 전용 목록)
        hud.drawButton = PileButton("DrawPile", root, "뽑을 카드", 390, -290, 190, 84, Teal, dashed, out hud.drawCountLabel);
        Anchor((RectTransform)hud.drawButton.transform, TopLeft);

        // 직업 패시브 상태(실제 값) + 설명 툴팁
        var passiveBorder = Image("PassiveChip", root, 640, -290, 270, 70, Gold);
        Anchor(passiveBorder.rectTransform, TopLeft);
        passiveBorder.raycastTarget = true; // 툴팁 hover 수신
        Image("Fill", passiveBorder.transform, 0, 0, 264, 64, DarkWood);
        hud.passiveLabel = Text("Label", passiveBorder.transform, "", 0, 0, 240, 60, 20);
        hud.passiveLabel.color = GoldText;
        hud.passiveChip = passiveBorder.gameObject;

        // ── 큐시트 · 연계 ──
        var cueBorder = Image("CueSheet", root, 0, -165, 300, 140, Gold);
        Anchor(cueBorder.rectTransform, TopCenter);
        Image("Fill", cueBorder.transform, 0, 0, 294, 134, Paper);
        Image("Pin", cueBorder.transform, -132, 56, 10, 10, Burgundy, knob);
        Centered(Text("Title", cueBorder.transform, "큐시트 · 연계 순서", 0, 46, 260, 28, 19), Ink).fontStyle = FontStyles.Bold;
        for (int i = 0; i < 3; i++)
        {
            float x = -90 + i * 90;
            var step = Image("Step" + (i + 1), cueBorder.transform, x, 4, 46, 46, new Color(0.25f, 0.3f, 0.28f));
            hud.cueSteps[i] = step;
            Centered(Text("Number", step.transform, (i + 1).ToString(), 0, 0, 40, 40, 26), GoldText).fontStyle = FontStyles.Bold;
            if (i < 2) Centered(Text("Arrow", cueBorder.transform, "→", x + 45, 4, 40, 40, 24), Ink);
        }
        hud.cueStatus = Centered(Text("Status", cueBorder.transform, "연계 대기 · 1번 카드로 시작", 0, -46, 280, 28, 17), Ink);

        // ── 턴 종료 티켓 ──
        var ticket = Rect("EndTurnTicket", root, -175, -165, 300, 110);
        Anchor(ticket, TopRight);
        var stub = Image("Stub", ticket, -105, 0, 90, 110, Burgundy);
        Centered(Text("Arrow", stub.transform, "→", 0, 14, 80, 50, 40), GoldText);
        hud.endTurnNumber = Centered(Text("Number", stub.transform, "No. 001", 0, -32, 84, 24, 15), GoldText);
        var body = Image("Body", ticket, 45, 0, 210, 110, dashed != null ? Color.white : Paper, dashed);
        if (dashed != null) { body.type = UnityEngine.UI.Image.Type.Sliced; body.pixelsPerUnitMultiplier = 2f; }
        body.raycastTarget = true;
        Centered(Text("Admit", body.transform, "ADMIT ONE · 다음 장면", 0, 34, 190, 22, 13), Burgundy);
        var endLabel = Centered(Text("Label", body.transform, "턴 종료", 0, 2, 190, 46, 36), Ink);
        endLabel.fontStyle = FontStyles.Bold;
        var hintBack = Image("HintBack", body.transform, 0, -34, 90, 22, new Color(0.2f, 0.12f, 0.08f));
        hud.endTurnHint = Centered(Text("Hint", hintBack.transform, "SPACE", 0, 0, 120, 22, 14), Color.white);
        hud.endTurnHint.textWrappingMode = TextWrappingModes.NoWrap;
        stub.raycastTarget = true;
        var endButton = ticket.gameObject.AddComponent<Button>();
        endButton.targetGraphic = body;
        hud.endTurnButton = endButton;
        hud.endTurnGroup = ticket.gameObject.AddComponent<CanvasGroup>();
        UnityEventTools.AddPersistentListener(endButton.onClick, ui.EndTurn);

        // ── 버린 카드 · 소멸 카드 ──
        hud.discardButton = PileButton("DiscardPile", root, "버린 카드", -280, -287, 170, 80, Burgundy, dashed, out hud.discardCountLabel);
        Anchor((RectTransform)hud.discardButton.transform, TopRight);
        hud.exhaustButton = PileButton("ExhaustPile", root, "소멸 카드", -95, -287, 170, 80, new Color(0.3f, 0.12f, 0.06f), dashed, out hud.exhaustCountLabel);
        Anchor((RectTransform)hud.exhaustButton.transform, TopRight);

        // ── 개발용 패널: 기존 디버그 텍스트(꺼진 상태). Inspector에서 켜서 확인 ──
        var dev = Image("DevPanel", root, 0, 0, 900, 220, new Color(0, 0, 0, 0.7f));
        Anchor(dev.rectTransform, new Vector2(0.5f, 0.5f));
        hud.devPanel = dev.gameObject;
        MoveDebugText(ui.turnLabel, dev.transform, 60);
        MoveDebugText(ui.status, dev.transform, -30);
        dev.gameObject.SetActive(false);

        // ── Overlay: 모달·툴팁. 카드 hover(sortingOrder 100)보다 위, 결과 창(600)보다 아래 ──
        RectTransform overlay = Rect("HudOverlay", root, 0, 0, 1920, 1080);
        StretchFull(overlay);
        var overlayCanvas = overlay.gameObject.AddComponent<Canvas>();
        overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        overlayCanvas.overrideSorting = true;
        overlayCanvas.sortingOrder = OverlaySorting;
        overlay.gameObject.AddComponent<GraphicRaycaster>();
        hud.overlayRoot = overlay;
        hud.modalCanvas = overlayCanvas;

        var blocker = Image("ModalBlocker", overlay, 0, 0, 1920, 1080, new Color(0, 0, 0, 0.6f));
        StretchFull(blocker.rectTransform);
        blocker.raycastTarget = true; // 뒤쪽 카드·턴 종료·버튼 포인터 입력 차단
        hud.modalBlocker = blocker.gameObject;
        blocker.gameObject.SetActive(false);

        // 더미 목록(읽기 전용)
        var pileModal = Rect("PileModal", overlay, 0, 0, 1920, 1080);
        StretchFull(pileModal);
        var pileBorder = Image("Border", pileModal, 0, 0, 780, 680, Gold);
        var pileBox = Image("Box", pileBorder.transform, 0, 0, 770, 670, Paper);
        pileBox.raycastTarget = true;
        hud.pileTitle = Centered(Text("Title", pileBox.transform, "버린 카드", 0, 290, 700, 56, 34), Burgundy);
        hud.pileTitle.fontStyle = FontStyles.Bold;
        var scrollRoot = Rect("Scroll", pileBox.transform, 0, -10, 700, 480);
        var scroll = scrollRoot.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 40f;
        var viewport = Image("Viewport", scrollRoot, 0, 0, 700, 480, Color.white);
        viewport.raycastTarget = true;
        viewport.gameObject.AddComponent<Mask>().showMaskGraphic = false;
        var content = Rect("Content", viewport.transform, 0, 0, 680, 480);
        content.anchorMin = new Vector2(0, 1);
        content.anchorMax = new Vector2(1, 1);
        content.pivot = new Vector2(0.5f, 1);
        content.anchoredPosition = Vector2.zero;
        content.sizeDelta = new Vector2(-20, 0);
        var listText = Text("List", content, "", 0, 0, 680, 480, 24);
        listText.rectTransform.anchorMin = new Vector2(0, 1);
        listText.rectTransform.anchorMax = new Vector2(1, 1);
        listText.rectTransform.pivot = new Vector2(0.5f, 1);
        listText.rectTransform.anchoredPosition = Vector2.zero;
        listText.rectTransform.sizeDelta = Vector2.zero;
        listText.alignment = TextAlignmentOptions.TopLeft;
        listText.textWrappingMode = TextWrappingModes.Normal;
        listText.color = Ink;
        var fitter = content.gameObject.AddComponent<VerticalLayoutGroup>();
        fitter.childControlHeight = true;
        fitter.childControlWidth = true;
        fitter.childForceExpandHeight = false;
        content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        scroll.viewport = viewport.rectTransform;
        scroll.content = content;
        hud.pileList = listText;
        hud.pileScroll = scroll;
        var pileClose = TicketButton("CloseButton", pileBox.transform, "닫기", 0, -290, 220, 60, cream);
        UnityEventTools.AddPersistentListener(pileClose.onClick, hud.CloseTopModal);
        hud.pileModal = pileModal.gameObject;
        pileModal.gameObject.SetActive(false);

        // 알림(설정 미연결 등)
        var notice = Rect("NoticeModal", overlay, 0, 0, 1920, 1080);
        StretchFull(notice);
        var noticeBorder = Image("Border", notice, 0, 0, 640, 300, Gold);
        var noticeBox = Image("Box", noticeBorder.transform, 0, 0, 630, 290, Paper);
        noticeBox.raycastTarget = true;
        hud.noticeTitle = Centered(Text("Title", noticeBox.transform, "", 0, 100, 560, 50, 32), Burgundy);
        hud.noticeTitle.fontStyle = FontStyles.Bold;
        hud.noticeBody = Centered(Text("Body", noticeBox.transform, "", 0, 15, 560, 100, 24), Ink);
        hud.noticeBody.textWrappingMode = TextWrappingModes.Normal;
        var noticeClose = TicketButton("CloseButton", noticeBox.transform, "닫기", 0, -100, 200, 56, cream);
        UnityEventTools.AddPersistentListener(noticeClose.onClick, hud.CloseTopModal);
        hud.noticeModal = notice.gameObject;
        notice.gameObject.SetActive(false);

        // 툴팁(입력 받지 않음)
        var tip = Image("Tooltip", overlay, 0, 0, 320, 80, new Color(0.12f, 0.08f, 0.06f, 0.96f));
        tip.rectTransform.pivot = new Vector2(0.5f, 1f);
        hud.tooltip = tip.rectTransform;
        hud.tooltipText = Text("Text", tip.transform, "", 0, 0, 296, 60, 20);
        StretchInset(hud.tooltipText.rectTransform, 12);
        hud.tooltipText.alignment = TextAlignmentOptions.TopLeft;
        hud.tooltipText.textWrappingMode = TextWrappingModes.Normal;
        hud.tooltipText.enableAutoSizing = false;
        hud.tooltipText.color = new Color(0.96f, 0.9f, 0.78f);
        tip.gameObject.SetActive(false);

        // ── 키 입력 ──
        var input = root.gameObject.AddComponent<BattleUiInput>();
        input.ui = ui;
        input.hud = hud;
        var handData = new SerializedObject(hand);
        input.cardRoot = handData.FindProperty("handArea").objectReferenceValue as RectTransform;

        // ── 이전 UI 정리: 지우지 않고 끈다 ──
        Undo.RecordObject(ui, Undo_);
        if (ui.endTurnButton != null && ui.endTurnButton != endButton && ui.endTurnButton.transform.parent == battleView)
            Deactivate(ui.endTurnButton.gameObject);
        ui.endTurnButton = endButton;
        ui.hud = hud;
        Transform hint = battleView.Find("DragHint");
        if (hint != null) Deactivate(hint.gameObject);

        Undo.RegisterCreatedObjectUndo(root.gameObject, Undo_);
        EditorUtility.SetDirty(ui);
        EditorSceneManager.MarkSceneDirty(stage.gameObject.scene);
        Debug.Log("전투 HUD를 만들었습니다. 무대 연결: " + (hud.stage != null ? "BattleStageView" : "없음") +
                  ", 설정창: " + (hud.settingsPanel != null ? "기존 Frontend 설정 재사용" : "없음(안내 모달)") +
                  ", 자산: 티켓 " + (cream != null) + "/점선 " + (dashed != null) + "/금화 " + (coin != null) + ". 씬은 저장하지 않았습니다.");
    }

    // ── 도우미 ─────────────────────────────────────────────

    static Sprite LoadSprite(string path, Vector4 border)
    {
        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) return null; // 자산 미도착: 단색 대체
        bool changed = false;
        if (importer.textureType != TextureImporterType.Sprite)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            changed = true;
        }
        if (border != Vector4.zero && importer.spriteBorder == Vector4.zero)
        {
            importer.spriteBorder = border;
            changed = true;
        }
        if (changed) importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    // 현재 anchoredPosition(중앙 기준 좌표)을 그대로 지정 anchor 기준 오프셋으로 사용한다.
    static void Anchor(RectTransform rect, Vector2 anchor)
    {
        Vector2 pos = rect.anchoredPosition;
        rect.anchorMin = rect.anchorMax = anchor;
        rect.anchoredPosition = pos;
    }

    static void StretchFull(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = Vector2.zero;
    }

    static void StretchInset(RectTransform rect, float inset)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(-inset * 2, -inset * 2);
    }

    static TextMeshProUGUI Centered(TextMeshProUGUI text, Color color)
    {
        text.alignment = TextAlignmentOptions.Center;
        text.color = color;
        return text;
    }

    static Button TicketButton(string name, Transform parent, string label, float x, float y, float w, float h, Sprite sprite)
    {
        var image = Image(name, parent, x, y, w, h, sprite != null ? Color.white : Paper, sprite);
        if (sprite != null) { image.type = UnityEngine.UI.Image.Type.Sliced; image.pixelsPerUnitMultiplier = 3f; }
        image.raycastTarget = true;
        var button = image.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        var colors = button.colors;
        colors.disabledColor = new Color(0.6f, 0.6f, 0.6f, 0.7f);
        button.colors = colors;
        var text = Centered(Text("Label", image.transform, label, 0, 0, w - 20, h - 8, 24), Ink);
        text.fontStyle = FontStyles.Bold;
        return button;
    }

    static Button PileButton(string name, Transform parent, string title, float x, float y, float w, float h, Color iconColor, Sprite frame, out TMP_Text count)
    {
        var image = Image(name, parent, x, y, w, h, frame != null ? Color.white : Paper, frame);
        if (frame != null) { image.type = UnityEngine.UI.Image.Type.Sliced; image.pixelsPerUnitMultiplier = 2f; }
        image.raycastTarget = true;
        var book = Image("Icon", image.transform, -w / 2 + 34, 0, 46, h - 16, iconColor);
        Image("Spine", book.transform, -18, 0, 6, h - 16, Gold);
        Text("Title", image.transform, title, 28, 18, w - 70, 24, 17).color = Ink;
        count = Text("Count", image.transform, "0", 28, -12, w - 70, 40, 34);
        count.color = Ink;
        count.fontStyle = FontStyles.Bold;
        var button = image.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        return button;
    }

    static void MoveDebugText(TMP_Text text, Transform devPanel, float y)
    {
        if (text == null) return;
        Undo.SetTransformParent(text.transform, devPanel, Undo_);
        var rect = text.rectTransform;
        Undo.RecordObject(rect, Undo_);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(0, y);
    }

    static void RescueDebugText(BattleUI ui, Transform battleView, Transform oldHud)
    {
        if (ui.turnLabel != null && ui.turnLabel.transform.IsChildOf(oldHud)) Undo.SetTransformParent(ui.turnLabel.transform, battleView, Undo_);
        if (ui.status != null && ui.status.transform.IsChildOf(oldHud)) Undo.SetTransformParent(ui.status.transform, battleView, Undo_);
    }

    static void Deactivate(GameObject target)
    {
        Undo.RecordObject(target, Undo_);
        target.SetActive(false);
    }
}
#endif
