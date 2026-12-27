#if UNITY_EDITOR
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using TMPro;
using static MapSceneBuilder;

// 열린 Test 씬의 전투 화면에 극장 무대·개체 표찰을 그 자리에서 배치하는 편집기 도구.
// - 전투 규칙·손패·HUD 스크립트는 바꾸지 않는다. 기존 몬스터 패널(BattleMonster)은 지우지 않고
//   투명한 카드 드롭/클릭 판정 영역으로 남긴다. 기존 label·체력바 오브젝트는 비활성화만 한다(참조 유지).
// - BattleMonster.selection 참조는 비운다(큰 단색 패널 색칠을 멈추기 위해). 선택 표시는 발밑 링이 대신한다.
// - 다시 실행하면 이 도구가 만든 StageRoot/StagePlates만 지우고 다시 만든다. 씬은 저장하지 않는다(대표 담당). Undo 가능.
public static class BattleStageSetup
{
    const string StageRootName = "StageRoot";
    const string PlateLayerName = "StagePlates";
    // 원본 Assets/Figma/ImageFills/a46e16414c8ebc13bcbb3e5914ac647be883b515.png의 바이트 복사본(자산 담당, MANIFEST 1절).
    // 원본 meta를 건드리지 않으려고 복사본만 임포트 설정한다.
    public const string StageFullPath = "Assets/Art/BattleUI/Background/TheaterStage_Full.png";

    static readonly Color Parchment = new Color(0.96f, 0.9f, 0.75f);
    static readonly Color Gold = new Color(0.62f, 0.47f, 0.24f);
    static readonly Color DarkWood = new Color(0.17f, 0.11f, 0.09f, 0.96f);
    static readonly Color HpRed = new Color(0.72f, 0.2f, 0.2f);

    const float MonsterW = 230f, MonsterH = 240f;
    const float PlayerW = 300f, PlayerH = 280f;

    // 씬 재생성 메뉴는 BattleUiSceneSetup의 통합 메뉴 하나만 제공한다.
    public static void Build()
    {
        if (Application.isPlaying) throw new System.Exception("Stop Play first.");
        var stage = Object.FindAnyObjectByType<StageManager>(FindObjectsInactive.Include);
        if (stage == null || stage.turns == null || stage.turns.battle == null || stage.turns.hand == null || stage.battleView == null)
            throw new System.Exception("전투가 연결된 Test 씬을 먼저 여세요.");
        // 원화가 아직 없으면 기존 도구로 먼저 설치한다.
        if (Object.FindObjectsByType<MonsterArtView>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length == 0)
            CombatArtSceneSetup.Build();

        BattleContext battle = stage.turns.battle;
        HandManager hand = stage.turns.hand;
        Transform battleView = stage.battleView.transform;
        CardEffectResolver effects = battle.GetComponent<CardEffectResolver>();
        const string undo = "Build Battle Stage";

        RemoveOld(battleView, StageRootName, undo);
        RemoveOld(battleView, PlateLayerName, undo);

        Transform background = battleView.Find("Background");
        Sprite knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
        Sprite bar = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");

        // ── 무대 레이어: 배경 바로 위, 모든 캐릭터 뒤 ──
        RectTransform root = Rect(StageRootName, battleView, 0, 0, 1920, 1080);
        root.SetSiblingIndex(background != null ? background.GetSiblingIndex() + 1 : 0);
        var view = root.gameObject.AddComponent<BattleStageView>();
        view.battle = battle;
        // 원본 합성 무대 1장(뒷배경·커튼·바닥 분리 불가). cover 크기·높이는 BattleStageView.ApplyArt가 정한다.
        view.stageFull = Image("StageFull", root, 0, 0, 1920, 1080, Color.white);
        view.stageFullSprite = ImportStageSprite();
        // 분리 레이어 슬롯: 별도 원본이 생길 때만 쓴다. 지금은 Sprite가 없어 ApplyArt에서 숨겨진다.
        view.backdrop = Image("Backdrop", root, 0, 70, 1500, 620, new Color(0.2f, 0.27f, 0.27f));
        view.floor = Image("Floor", root, 0, -195, 1640, 130, new Color(0.3f, 0.2f, 0.13f));
        view.apron = Image("Apron", root, 0, -280, 1920, 40, new Color(0.16f, 0.1f, 0.07f));
        view.curtainLeft = Image("CurtainLeft", root, -830, 60, 260, 720, new Color(0.36f, 0.09f, 0.1f));
        view.curtainRight = Image("CurtainRight", root, 830, 60, 260, 720, new Color(0.36f, 0.09f, 0.1f));
        view.valance = Image("Valance", root, 0, 345, 1920, 90, new Color(0.42f, 0.1f, 0.12f));
        RectTransform ringLayer = Rect("RingLayer", root, 0, 0, 1920, 1080);
        // Image()는 raycastTarget=false로 만든다. 카드 드롭 빈 공간 판정은 기존 Background가 계속 받는다.

        // ── 플레이어 ──
        var playerArt = Object.FindAnyObjectByType<PlayerArtView>(FindObjectsInactive.Include);
        if (playerArt == null || playerArt.image == null) throw new System.Exception("PlayerArtView가 없습니다.");
        RectTransform playerBody = playerArt.image.rectTransform;
        Undo.RecordObject(playerBody, undo);
        SetBody(playerBody, PlayerW, PlayerH);
        Transform playerHead = Anchor("HeadAnchor", playerBody, 1, undo);
        Transform playerFoot = Anchor("FootAnchor", playerBody, 0, undo);
        view.playerBody = playerBody;

        // ── 표찰 레이어: 몬스터·플레이어 위, 손패·결과 창 아래 ──
        int top = playerBody.GetSiblingIndex();
        foreach (CardTarget t in battle.enemies)
            if (t != null && t.transform.parent == battleView) top = Mathf.Max(top, t.transform.GetSiblingIndex());
        RectTransform plates = Rect(PlateLayerName, battleView, 0, 0, 1920, 1080);
        plates.SetSiblingIndex(top + 1);
        var group = plates.gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false; // 표찰이 카드 드롭·버튼을 막지 않게
        group.interactable = false;
        view.plateLayer = plates;
        view.plateGroup = group;

        view.player = MakeActor("Actor_Player", plates, ringLayer, null, battle, hand, effects, playerHead, playerFoot, knob, bar);

        // ── 몬스터 슬롯 ──
        var arts = Object.FindObjectsByType<MonsterArtView>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < battle.enemies.Count; i++)
        {
            BattleMonster enemy = battle.enemies[i] as BattleMonster;
            if (enemy == null || !(enemy.transform is RectTransform)) throw new System.Exception("적 슬롯 " + i + "이 BattleMonster(UI)가 아닙니다.");
            RectTransform panel = (RectTransform)enemy.transform;
            Undo.RecordObject(panel, undo);
            Undo.RecordObject(enemy, undo);
            SetBody(panel, MonsterW, MonsterH);

            // 큰 단색 패널 제거: 그래픽은 투명, raycast는 유지(카드 드롭·클릭 대상 판정).
            var panelImage = panel.GetComponent<UnityEngine.UI.Image>();
            if (panelImage != null)
            {
                Undo.RecordObject(panelImage, undo);
                panelImage.color = new Color(0, 0, 0, 0);
                panelImage.raycastTarget = true;
            }
            enemy.selection = null; // BattleMonster.Update가 패널 색을 덮어쓰지 않게
            if (enemy.label != null) Deactivate(enemy.label.gameObject, undo);
            if (enemy.healthBar != null && enemy.healthBar.transform.parent != panel) Deactivate(enemy.healthBar.transform.parent.gameObject, undo);

            foreach (MonsterArtView art in arts)
            {
                if (art.monster != enemy || art.image == null) continue;
                RectTransform r = art.image.rectTransform;
                Undo.RecordObject(r, undo);
                r.anchorMin = r.anchorMax = new Vector2(0.5f, 0f);
                r.pivot = new Vector2(0.5f, 0f);
                r.anchoredPosition = Vector2.zero;
                r.sizeDelta = new Vector2(MonsterW, MonsterH);
            }

            Transform head = Anchor("HeadAnchor", panel, 1, undo);
            Transform foot = Anchor("FootAnchor", panel, 0, undo);
            view.monsters.Add(MakeActor("Actor_" + enemy.name, plates, ringLayer, enemy, battle, hand, effects, head, foot, knob, bar));
        }
        view.LayoutMonsters(true);
        view.ApplyArt();
        // 이 메뉴만 다시 실행해도 기존 HUD의 무대 참조가 끊어지지 않게 한다.
        var existingHud = Object.FindAnyObjectByType<BattleHudView>(FindObjectsInactive.Include);
        if (existingHud != null)
        {
            Undo.RecordObject(existingHud, undo);
            existingHud.stage = view;
        }

        // 원화 설치 도구의 테스트 안내 글자는 상단 HUD 자리와 겹친다. 지우지 않고 끈다.
        Transform note = battleView.Find("CombatArtTestNote");
        if (note != null) Deactivate(note.gameObject, undo);

        Undo.RegisterCreatedObjectUndo(root.gameObject, undo);
        Undo.RegisterCreatedObjectUndo(plates.gameObject, undo);
        EditorSceneManager.MarkSceneDirty(stage.gameObject.scene);
        Debug.Log("전투 무대를 배치했습니다(몬스터 슬롯 " + view.monsters.Count + " + 플레이어). 씬은 저장하지 않았습니다. Tools/Combat/Check Battle Stage로 확인하세요.");
    }

    // 복사본만 Sprite(Single, 중앙 pivot, 밉맵 없음, 2048)로 맞춘다. 이미 맞으면 meta를 다시 쓰지 않는다.
    static Sprite ImportStageSprite()
    {
        AssetDatabase.ImportAsset(StageFullPath);
        var importer = AssetImporter.GetAtPath(StageFullPath) as TextureImporter;
        if (importer == null) throw new System.Exception("무대 배경을 찾지 못했습니다: " + StageFullPath);
        if (!IsStageImport(importer))
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.mipmapEnabled = false;
            importer.maxTextureSize = 2048;
            importer.alphaIsTransparency = false; // 불투명 원본
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.spriteAlignment = (int)SpriteAlignment.Center;
            importer.SetTextureSettings(settings);
            importer.SaveAndReimport();
        }
        Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(StageFullPath);
        if (sprite == null) throw new System.Exception("Sprite로 불러오지 못했습니다: " + StageFullPath);
        return sprite;
    }

    static bool IsStageImport(TextureImporter importer)
    {
        return importer.textureType == TextureImporterType.Sprite &&
               importer.spriteImportMode == SpriteImportMode.Single &&
               !importer.mipmapEnabled && importer.maxTextureSize >= 2048;
    }

    static void RemoveOld(Transform parent, string name, string undo)
    {
        Transform old = parent.Find(name);
        while (old != null)
        {
            Undo.DestroyObjectImmediate(old.gameObject);
            old = parent.Find(name);
        }
    }

    static void Deactivate(GameObject go, string undo)
    {
        if (!go.activeSelf) return;
        Undo.RecordObject(go, undo);
        go.SetActive(false);
    }

    // 몸체(원화·판정 영역): 하단 중앙 pivot. 위치는 BattleStageView가 정한다.
    static void SetBody(RectTransform body, float w, float h)
    {
        body.anchorMin = body.anchorMax = new Vector2(0.5f, 0.5f);
        body.pivot = new Vector2(0.5f, 0f);
        body.sizeDelta = new Vector2(w, h);
    }

    // 머리(y=1)·발(y=0) 기준점. 이미 있으면 재사용.
    static Transform Anchor(string name, RectTransform body, float y, string undo)
    {
        Transform existing = body.Find(name);
        RectTransform r = existing as RectTransform;
        if (r == null)
        {
            r = Rect(name, body, 0, 0, 1, 1);
            Undo.RegisterCreatedObjectUndo(r.gameObject, undo);
        }
        else Undo.RecordObject(r, undo);
        r.anchorMin = r.anchorMax = new Vector2(0.5f, y);
        r.anchoredPosition = Vector2.zero;
        return r;
    }

    static BattleActorView MakeActor(string name, RectTransform plates, RectTransform ringLayer, BattleMonster monster,
        BattleContext battle, HandManager hand, CardEffectResolver effects, Transform head, Transform foot, Sprite knob, Sprite bar)
    {
        RectTransform root = Rect(name, plates, 0, 0, 1, 1);
        var actor = root.gameObject.AddComponent<BattleActorView>();
        actor.monster = monster;
        actor.battle = battle;
        actor.hand = hand;
        actor.effects = effects;
        actor.headAnchor = head;
        actor.footAnchor = foot;

        // 발밑 링
        var ring = Image(name + "_Ring", ringLayer, 0, 0, monster != null ? 200 : 240, 44, actor.ringIdle, knob);
        actor.ring = ring;

        // 발 아래 표찰: [방패 방어도] 이름 / HP 게이지
        var frame = Image("InfoPlate", root, 0, 0, 228, 52, Gold);
        actor.infoPlate = frame.rectTransform;
        actor.infoFrame = frame;
        Image("Back", frame.transform, 0, 0, 222, 46, DarkWood);
        var shield = Image("BlockIcon", frame.transform, -88, 0, 36, 38, new Color(0.45f, 0.14f, 0.12f), knob);
        actor.blockText = Text("Block", shield.transform, "0", 0, 0, 36, 30, 18);
        actor.blockText.alignment = TextAlignmentOptions.Center;
        actor.blockText.color = Parchment;
        actor.nameText = Text("Name", frame.transform, "", 18, 11, 170, 22, 16);
        actor.nameText.alignment = TextAlignmentOptions.Center;
        actor.nameText.color = Parchment;
        Fit(actor.nameText, 11);
        var track = Image("HpTrack", frame.transform, 18, -10, 170, 16, new Color(0.08f, 0.05f, 0.04f), bar);
        track.type = UnityEngine.UI.Image.Type.Sliced;
        actor.hpFill = Image("HpFill", track.transform, 0, 0, 170, 16, HpRed, bar);
        actor.hpFill.type = UnityEngine.UI.Image.Type.Filled;
        actor.hpFill.fillMethod = UnityEngine.UI.Image.FillMethod.Horizontal;
        actor.hpText = Text("Hp", track.transform, "", 0, 0, 170, 18, 13);
        actor.hpText.alignment = TextAlignmentOptions.Center;
        actor.hpText.color = Color.white;
        actor.statusText = Text("Status", frame.transform, "", 0, -40, 280, 22, 14);
        actor.statusText.alignment = TextAlignmentOptions.Center;
        actor.statusText.color = new Color(1f, 0.85f, 0.55f);
        Fit(actor.statusText, 10);
        actor.statusText.gameObject.SetActive(false);

        // 머리 위 다음 행동 표찰 (플레이어 없음)
        if (monster != null)
        {
            var intentFrame = Image("IntentPlate", root, 0, 0, 246, 84, Gold);
            actor.intentPlate = intentFrame.rectTransform;
            actor.intentBack = Image("Back", intentFrame.transform, 0, 0, 240, 78, actor.attackColor);
            actor.intentCaption = Text("Caption", intentFrame.transform, "", 0, 26, 228, 18, 13);
            actor.intentCaption.alignment = TextAlignmentOptions.Center;
            actor.intentCaption.color = new Color(0.92f, 0.82f, 0.62f);
            Fit(actor.intentCaption, 10);
            actor.intentName = Text("Action", intentFrame.transform, "", 0, 2, 228, 32, 24);
            actor.intentName.alignment = TextAlignmentOptions.Center;
            actor.intentName.color = Parchment;
            Fit(actor.intentName, 14);
            var breakLabel = Text("BreakLabel", intentFrame.transform, "브레이크", -82, -26, 64, 16, 12);
            breakLabel.color = new Color(0.92f, 0.82f, 0.62f);
            var breakTrack = Image("BreakTrack", intentFrame.transform, 30, -26, 150, 8, new Color(0.08f, 0.05f, 0.04f), bar);
            actor.breakFill = Image("BreakFill", breakTrack.transform, 0, 0, 150, 8, new Color(0.95f, 0.9f, 0.8f), bar);
            actor.breakFill.type = UnityEngine.UI.Image.Type.Filled;
            actor.breakFill.fillMethod = UnityEngine.UI.Image.FillMethod.Horizontal;
            actor.breakFill.fillAmount = 0;
        }
        HealthPlateStyle.Apply(actor);
        MonsterIntentStyle.Apply(actor);
        return actor;
    }

    static void Fit(TMP_Text text, float min)
    {
        text.fontSizeMax = text.fontSize;
        text.fontSizeMin = min;
        text.enableAutoSizing = true;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new System.Exception("Battle stage check failed: " + message);
    }

    // Build 뒤 편집 상태 또는 Play 중에 실행. 데이터를 바꾸지 않는다.
    [MenuItem("Tools/Combat/Check Battle Stage")]
    public static void CheckSetup()
    {
        var stage = Object.FindAnyObjectByType<StageManager>(FindObjectsInactive.Include);
        Check(stage != null && stage.turns != null && stage.turns.battle != null, "전투 연결");
        BattleContext battle = stage.turns.battle;
        var views = Object.FindObjectsByType<BattleStageView>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        Check(views.Length == 1, "BattleStageView는 1개 (현재 " + views.Length + ")");
        BattleStageView view = views[0];
        Check(view.battle == battle, "무대 → BattleContext");
        Check(view.stageFull != null && view.stageFull.sprite != null, "무대 원본 Sprite 연결");
        Check(view.player != null && view.player.IsPlayer && view.player.battle == battle, "플레이어 표찰");
        Check(view.plateGroup != null, "표찰 레이어 연결");
        foreach (UnityEngine.UI.Image image in view.GetComponentsInChildren<UnityEngine.UI.Image>(true))
            Check(!image.raycastTarget, "무대 그림 raycast 끔: " + image.name);
        foreach (UnityEngine.UI.Graphic g in view.plateLayer.GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
            Check(!g.raycastTarget || (g.name == "Status" && g.GetComponentInParent<BattleActorView>(true) != null), "상태 툴팁 외 표찰 raycast 끔: " + g.name);
        int slots = 0;
        foreach (CardTarget target in battle.enemies)
        {
            BattleMonster enemy = target as BattleMonster;
            if (enemy == null) continue;
            slots++;
            BattleActorView actor = view.FindActor(enemy);
            Check(actor != null, enemy.name + " 표찰");
            Check(actor.headAnchor != null && actor.footAnchor != null && actor.ring != null && actor.intentPlate != null, enemy.name + " anchor/링/의도 표찰");
            var panel = enemy.GetComponent<UnityEngine.UI.Image>();
            Check(panel != null && panel.raycastTarget && panel.color.a == 0, enemy.name + " 투명 판정 영역");
            Check(enemy.selection == null, enemy.name + " 기존 selection 색칠 해제");
            Check(enemy.label != null && !enemy.label.gameObject.activeSelf, enemy.name + " 기존 label 숨김(참조 유지)");
        }
        Check(view.monsters.Count == slots, "표찰 수 = 슬롯 수");
        Check(view.plateLayer.GetSiblingIndex() > view.playerBody.GetSiblingIndex(), "표찰이 플레이어 원화 위");
        Debug.Log("PASS: 전투 무대 — 슬롯 " + slots + "개 + 플레이어 표찰, raycast 통과, 기존 표시 숨김.");
    }
}
#endif
