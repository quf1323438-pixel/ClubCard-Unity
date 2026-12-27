#if UNITY_EDITOR
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using TMPro;
using static MapSceneBuilder;

// 현재 Test 씬 위에 시작 화면(타이틀→초대장→직업 선택→1막 개막)을 추가하는 편집기 도구.
// - 기존 지도/전투/상점 오브젝트는 수정·이동·삭제하지 않는다. 새 FrontendCanvas/FrontendSystem만 만든다.
// - 이미 설치돼 있으면 중단한다(중복 설치 방지).
// - 씬은 저장하지 않는다. 결과를 확인한 뒤 대표가 직접 저장한다. Ctrl+Z로 되돌릴 수 있다.
public static class FrontendSceneSetup
{
    const string CanvasName = "FrontendCanvas";
    const string SystemName = "FrontendSystem";
    // 출처가 Sources.json에 기록된 기존 공용 무대 배경. 타이틀 원본(538:4852) 이미지가 아니므로 화면에 임시 표시한다.
    const string TempBackgroundPath = "Assets/RoomServices/Art/EncounterStage.png";
    // 직업 원화: Figma 538:4910 직업 선택 화면의 원화와 외형 대조로 확인한 기존 가져오기 자산(전사/마법사/궁수 순).
    // 파일 단위 export 대응은 확인하지 못했다. docs/FRONTEND_IMPLEMENTATION.md 참조.
    static readonly string[] JobArtPaths = {
        "Assets/Figma/ImageFills/82eba379168f2fcd30b4d2d3aa2401e9e05d1234.png", // 전사: 노란 검 궤적
        "Assets/Figma/ImageFills/e25d03960e7b8e2bc0b1b069186a96b8a349fc21.png", // 마법사: 파란 마력탄
        "Assets/Figma/ImageFills/9adb86968069c991586b2f11f9e927d278c0ee6c.png", // 궁수: 활 당기기
    };

    static readonly Color Gold = new Color(0.85f, 0.66f, 0.3f);
    static readonly Color DeepRed = new Color(0.36f, 0.08f, 0.08f);
    static readonly Color Paper = new Color(0.92f, 0.85f, 0.68f);
    static readonly Color Cream = new Color(1f, 0.87f, 0.61f);

    [MenuItem("Tools/Frontend/Add Start Screens")]
    public static void Build()
    {
        if (Application.isPlaying) throw new System.Exception("Stop Play first.");
        if (Object.FindAnyObjectByType<FrontendController>(FindObjectsInactive.Include) != null || GameObject.Find(CanvasName) != null)
            throw new System.Exception("시작 화면이 이미 설치돼 있습니다. 중복 설치하지 않습니다.");
        var stage = Object.FindAnyObjectByType<StageManager>(FindObjectsInactive.Include);
        if (stage == null || stage.map == null || stage.turns == null || stage.turns.hand == null)
            throw new System.Exception("지도·전투가 연결된 Test 씬을 먼저 여세요.");
        var database = Object.FindAnyObjectByType<CardDatabase>(FindObjectsInactive.Include);
        if (database == null) throw new System.Exception("CardDatabase를 찾지 못했습니다.");
        Sprite background = AssetDatabase.LoadAssetAtPath<Sprite>(TempBackgroundPath);
        Sprite bulb = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");

        // ── 루트 ──
        var canvasObject = new GameObject(CanvasName, typeof(RectTransform), typeof(Canvas), typeof(UnityEngine.UI.CanvasScaler), typeof(UnityEngine.UI.GraphicRaycaster));
        var canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10; // 기존 MapCanvas(0) 위
        var scaler = canvasObject.GetComponent<UnityEngine.UI.CanvasScaler>();
        scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.screenMatchMode = UnityEngine.UI.CanvasScaler.ScreenMatchMode.Expand;
        Undo.RegisterCreatedObjectUndo(canvasObject, "Add Start Screens");

        var system = new GameObject(SystemName);
        Undo.RegisterCreatedObjectUndo(system, "Add Start Screens");
        var ui = system.AddComponent<FrontendController>();
        ui.stage = stage;
        ui.map = stage.map;
        ui.cardDatabase = database;
        ui.root = canvasObject;

        // ── 타이틀 (Figma 538:4852: 커튼·어두운 무대, 금색 전구 마키 제목, 세로 버튼, 붉은·금색 테두리) ──
        var title = Screen("Title", canvasObject.transform, background);
        var marqueeBorder = Image("MarqueeBorder", title, 0, 190, 860, 300, Gold);
        var marquee = Image("Marquee", marqueeBorder.transform, 0, 0, 836, 276, DeepRed);
        for (int i = 0; i < 22; i++) // 위·아래 전구
        {
            float x = -400 + i * (800f / 21);
            Image("Bulb", marqueeBorder.transform, x, 138, 16, 16, Cream, bulb);
            Image("Bulb", marqueeBorder.transform, x, -138, 16, 16, Cream, bulb);
        }
        for (int i = 0; i < 7; i++) // 좌·우 전구
        {
            float y = -105 + i * 35f;
            Image("Bulb", marqueeBorder.transform, -418, y, 16, 16, Cream, bulb);
            Image("Bulb", marqueeBorder.transform, 418, y, 16, 16, Cream, bulb);
        }
        var gameTitle = Centered(Text("GameTitle", marquee.transform, "Spellbound Act", 0, 35, 760, 110, 78), Cream);
        gameTitle.fontStyle = FontStyles.Bold;
        Centered(Text("GameSubtitle", marquee.transform, "스펠바운드 액트", 0, -65, 760, 60, 40), Gold);
        var newGame = TitleButton("NewGameButton", title, "새 게임", -110);
        var titleSettings = TitleButton("SettingsButton", title, "설정", -215);
        var quit = TitleButton("QuitButton", title, "게임 종료", -320);
        UnityEventTools.AddPersistentListener(newGame.onClick, ui.OnNewGame);
        UnityEventTools.AddPersistentListener(titleSettings.onClick, ui.OpenSettings);
        UnityEventTools.AddPersistentListener(quit.onClick, ui.OpenQuitConfirm);
        TempNote(title, "임시 배경: 공용 무대 이미지(EncounterStage) · 타이틀 원본 이미지 미반영");
        ui.titleScreen = title.gameObject;

        // ── 도입 이야기·초대장 (원문 미확보: 임시 문구) ──
        var invitation = Screen("Invitation", canvasObject.transform, background);
        var letterBorder = Image("LetterBorder", invitation, 0, 40, 1000, 720, Gold);
        var letter = Image("Letter", letterBorder.transform, 0, 0, 980, 700, Paper);
        var inviteTitle = Centered(Text("Title", letter.transform, "초대장", 0, 280, 800, 80, 52), DeepRed);
        inviteTitle.fontStyle = FontStyles.Bold;
        var inviteBody = Centered(Text("Body", letter.transform,
            "당신을 오늘 밤의 무대에 초대합니다.\n\n" +
            "<size=70%>[임시 문구] 도입 이야기·초대장 원문은 아직 반영되지 않았습니다.\nFigma 원문 확인 후 교체합니다.</size>",
            0, 20, 820, 420, 34), new Color(0.4f, 0.22f, 0.1f));
        inviteBody.textWrappingMode = TextWrappingModes.Normal;
        var inviteBack = Button("BackButton", invitation, "뒤로", -260, -400, 300, 80);
        var inviteNext = Button("ContinueButton", invitation, "초대에 응한다", 260, -400, 380, 80);
        UnityEventTools.AddPersistentListener(inviteBack.onClick, ui.OnBack);
        UnityEventTools.AddPersistentListener(inviteNext.onClick, ui.OnInvitationContinue);
        TempNote(invitation, "임시 배경·임시 문구");
        ui.invitationScreen = invitation.gameObject;

        // ── 직업 선택 (538:4895 / 538:4910) ──
        // 좌측 약 2/3: 전신 패널 3개 / 우측 약 1/3: 위 패시브·아래 시작 덱 종이 패널 / 우상단 설정 / 우하단 타이틀·시작.
        var jobs = Screen("JobSelect", canvasObject.transform, background);
        var heading = Centered(Text("Heading", jobs, "직업 선택", -315, 470, 800, 70, 46), Cream);
        heading.fontStyle = FontStyles.Bold;
        string[] jobNames = { "전사", "마법사", "궁수" };
        ui.jobFrames = new UnityEngine.UI.Image[3];
        for (int i = 0; i < 3; i++)
        {
            float x = -730 + i * 415;
            var frame = Image("Job_" + i, jobs, x, 0, 390, 800, Gold);
            frame.raycastTarget = true;
            var inner = Image("Inner", frame.transform, 0, 0, 374, 784, DeepRed);
            Sprite jobArt = AssetDatabase.LoadAssetAtPath<Sprite>(JobArtPaths[i]);
            var art = Image("Art", inner.transform, 0, 60, 360, 560, jobArt != null ? Color.white : new Color(0.2f, 0.12f, 0.1f), jobArt);
            art.preserveAspect = true;
            if (jobArt == null) Centered(Text("MissingArt", inner.transform, "원화 없음(임시)", 0, 60, 340, 60, 26), Cream);
            var label = Centered(Text("Name", inner.transform, jobNames[i], 0, -320, 340, 70, 44), Cream);
            label.fontStyle = FontStyles.Bold;
            var select = frame.gameObject.AddComponent<UnityEngine.UI.Button>();
            select.targetGraphic = inner;
            UnityEventTools.AddIntPersistentListener(select.onClick, ui.SelectJob, i);
            ui.jobFrames[i] = frame;
        }
        var passiveBorder = Image("PassiveBorder", jobs, 640, 175, 580, 450, Gold);
        var passivePaper = Image("PassivePaper", passiveBorder.transform, 0, 0, 564, 434, Paper);
        ui.jobName = Text("JobName", passivePaper.transform, "직업을 선택하세요", 0, 180, 510, 56, 36);
        ui.jobName.fontStyle = FontStyles.Bold;
        ui.jobPassives = Text("Passives", passivePaper.transform, "", 0, -30, 510, 350, 21);
        ui.jobPassives.alignment = TextAlignmentOptions.TopLeft;
        ui.jobPassives.textWrappingMode = TextWrappingModes.Normal;
        ui.jobPassives.enableAutoSizing = true; // 긴 설명도 종이 패널 밖으로 넘치지 않게 줄인다.
        ui.jobPassives.fontSizeMin = 13;
        ui.jobPassives.fontSizeMax = 21;
        var deckBorder = Image("DeckBorder", jobs, 640, -235, 580, 350, Gold);
        var deckPaper = Image("DeckPaper", deckBorder.transform, 0, 0, 564, 334, Paper);
        Text("DeckHeading", deckPaper.transform, "시작 덱", 0, 138, 510, 44, 28).fontStyle = FontStyles.Bold;
        ui.startingDeckList = Text("StartingDeck", deckPaper.transform, "", 0, -22, 510, 270, 19);
        ui.startingDeckList.alignment = TextAlignmentOptions.TopLeft;
        ui.startingDeckList.textWrappingMode = TextWrappingModes.Normal;
        ui.startingDeckList.enableAutoSizing = true; // 테스트 덱 12장도 잘리지 않게 줄인다.
        ui.startingDeckList.fontSizeMin = 11;
        ui.startingDeckList.fontSizeMax = 19;
        var jobSettings = Button("SettingsButton", jobs, "설정", 840, 470, 180, 70);
        var jobTitle = Button("TitleButton", jobs, "타이틀", 455, -465, 210, 80);
        ui.confirmButton = Button("ConfirmButton", jobs, "직업을 선택하세요", 735, -465, 330, 80);
        ui.confirmLabel = ui.confirmButton.GetComponentInChildren<TMP_Text>();
        ui.confirmLabel.enableAutoSizing = true;
        ui.confirmLabel.fontSizeMin = 18;
        ui.confirmLabel.fontSizeMax = 28;
        UnityEventTools.AddPersistentListener(jobSettings.onClick, ui.OpenSettings);
        UnityEventTools.AddPersistentListener(jobTitle.onClick, ui.ShowTitle);
        UnityEventTools.AddPersistentListener(ui.confirmButton.onClick, ui.ConfirmJob);
        TempNote(jobs, "임시 배경 · 시작 덱은 현재 CSV 테스트 덱", -560);
        ui.jobSelectScreen = jobs.gameObject;

        // ── 1막 개막 ──
        var act = Screen("ActOpening", canvasObject.transform, background);
        var actTitle = Centered(Text("Title", act, "제1막 개막", 0, 180, 1200, 140, 96), Cream);
        actTitle.fontStyle = FontStyles.Bold;
        ui.actOpeningDescription = Centered(Text("Description", act, "", 0, -30, 1200, 200, 36), Cream);
        var toMap = Button("ContinueButton", act, "대본 지도로", 0, -300, 420, 90);
        UnityEventTools.AddPersistentListener(toMap.onClick, ui.OnActOpeningContinue);
        TempNote(act, "임시 배경 · 1막 개막 원본 이미지 미반영");
        ui.actOpeningScreen = act.gameObject;

        // ── 공통 창: 설정 / 종료 확인 (항상 화면들보다 뒤 형제 = 위에 그림) ──
        var settings = Modal("SettingsPanel", canvasObject.transform, "설정",
            "설정 항목은 아직 정해지지 않았습니다.\n<size=75%>(열기/닫기만 연결됨)</size>", out var settingsBox);
        var closeSettings = Button("CloseButton", settingsBox, "닫기", 0, -140, 300, 75);
        UnityEventTools.AddPersistentListener(closeSettings.onClick, ui.CloseSettings);
        ui.settingsPanel = settings;

        var quitPanel = Modal("QuitConfirmPanel", canvasObject.transform, "게임 종료", "게임을 종료할까요?", out var quitBox);
        var quitYes = Button("ConfirmButton", quitBox, "종료", -170, -140, 280, 75);
        var quitNo = Button("CancelButton", quitBox, "취소", 170, -140, 280, 75);
        UnityEventTools.AddPersistentListener(quitYes.onClick, ui.ConfirmQuit);
        UnityEventTools.AddPersistentListener(quitNo.onClick, ui.CancelQuit);
        ui.quitConfirmPanel = quitPanel;

        // 편집 상태에서는 타이틀만 보이게 둔다. 실행 시 FrontendController.Start가 다시 정리한다.
        invitation.gameObject.SetActive(false);
        jobs.gameObject.SetActive(false);
        act.gameObject.SetActive(false);
        settings.SetActive(false);
        quitPanel.SetActive(false);

        // 입력 장치는 기존 EventSystem을 사용한다. 없을 때만 하나 만든다.
        if (Object.FindAnyObjectByType<EventSystem>(FindObjectsInactive.Include) == null)
        {
            var events = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            events.GetComponent<InputSystemUIInputModule>().AssignDefaultActions();
            Undo.RegisterCreatedObjectUndo(events, "Add Start Screens");
        }

        EditorUtility.SetDirty(ui);
        EditorSceneManager.MarkSceneDirty(system.scene);
        Debug.Log("시작 화면을 추가했습니다. 씬은 저장하지 않았습니다. Tools/Frontend/Check Setup으로 확인한 뒤 저장하세요.");
    }

    static RectTransform Screen(string name, Transform parent, Sprite background)
    {
        var screen = Stretch(Rect(name, parent, 0, 0, 1920, 1080));
        var image = Image("Background", screen, 0, 0, 1920, 1080, background != null ? Color.white : new Color(0.12f, 0.08f, 0.07f), background);
        Stretch(image.rectTransform);
        image.raycastTarget = true; // 아래 지도 클릭 차단
        var shade = Image("Shade", screen, 0, 0, 1920, 1080, new Color(0, 0, 0, 0.45f));
        Stretch(shade.rectTransform);
        return screen;
    }

    static RectTransform Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.sizeDelta = Vector2.zero;
        rect.anchoredPosition = Vector2.zero;
        return rect;
    }

    static TextMeshProUGUI Centered(TextMeshProUGUI label, Color color)
    {
        label.alignment = TextAlignmentOptions.Center;
        label.color = color;
        return label;
    }

    static UnityEngine.UI.Button TitleButton(string name, Transform parent, string label, float y)
    {
        var button = Button(name, parent, label, 0, y, 420, 86);
        button.GetComponentInChildren<TMP_Text>().fontSize = 34;
        return button;
    }

    static void TempNote(Transform screen, string text, float x = 560)
    {
        var note = Text("TempNote", screen, text, x, -515, 780, 36, 18);
        note.alignment = x < 0 ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.MidlineRight;
        note.color = new Color(1f, 1f, 1f, 0.6f);
    }

    static GameObject Modal(string name, Transform parent, string title, string body, out Transform box)
    {
        var overlay = Image(name, parent, 0, 0, 1920, 1080, new Color(0, 0, 0, 0.7f));
        Stretch(overlay.rectTransform);
        overlay.raycastTarget = true;
        var border = Image("Border", overlay.transform, 0, 0, 820, 420, Gold);
        var inner = Image("Box", border.transform, 0, 0, 800, 400, Paper);
        var heading = Centered(Text("Title", inner.transform, title, 0, 130, 700, 70, 40), DeepRed);
        heading.fontStyle = FontStyles.Bold;
        Centered(Text("Body", inner.transform, body, 0, 20, 700, 130, 28), new Color(0.4f, 0.22f, 0.1f));
        box = inner.transform;
        return overlay.gameObject;
    }
}
#endif
