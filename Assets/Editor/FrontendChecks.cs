#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;

// 시작 화면 검사.
// - CheckSetup(): 편집 상태. FrontendSceneSetup.Build() 뒤 참조·버튼 연결·중복 설치를 확인한다.
// - Run() / Run(jobIndex): Play 시작 직후(타이틀 화면 상태)에서 흐름 전체를 확인한다.
//   Run은 실제로 새 모험을 하나 만들고 지도 화면으로 넘어간다. 직업마다 Play를 새로 시작해 실행한다.
public static class FrontendChecks
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new System.Exception("Frontend check failed: " + message);
    }

    static void CheckButton(UnityEngine.UI.Button button, string method, string where)
    {
        Check(button != null, where + " 버튼 없음");
        bool found = false;
        int count = button.onClick.GetPersistentEventCount();
        for (int i = 0; i < count; i++)
        {
            Check(button.onClick.GetPersistentTarget(i) is FrontendController, where + " 대상이 FrontendController가 아님");
            if (button.onClick.GetPersistentMethodName(i) == method) found = true;
        }
        Check(count == 1, where + " 리스너는 1개여야 함 (현재 " + count + ")");
        Check(found, where + " → " + method + " 연결");
    }

    static UnityEngine.UI.Button FindButton(GameObject screen, string path)
    {
        Transform child = screen.transform.Find(path);
        return child != null ? child.GetComponent<UnityEngine.UI.Button>() : null;
    }

    [MenuItem("Tools/Frontend/Check Setup (Edit Mode)")]
    public static void CheckSetup()
    {
        Check(!Application.isPlaying, "편집 상태에서 실행하세요.");
        var controllers = Object.FindObjectsByType<FrontendController>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        Check(controllers.Length == 1, "FrontendController는 1개여야 함 (현재 " + controllers.Length + ")");
        var canvases = 0;
        foreach (var canvas in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (canvas.name == "FrontendCanvas") canvases++;
        Check(canvases == 1, "FrontendCanvas는 1개여야 함 (현재 " + canvases + ")");
        var events = Object.FindObjectsByType<UnityEngine.EventSystems.EventSystem>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        Check(events.Length == 1, "EventSystem은 1개여야 함 (현재 " + events.Length + ")");

        FrontendController ui = controllers[0];
        Check(ui.stage != null && ui.map != null && ui.cardDatabase != null, "기존 시스템 참조");
        Check(ui.stage.map == ui.map, "StageManager와 같은 MapNode");
        // 확정 시 StartNewRun이 사용하는 기존 연결. 누락되면 확정 도중 예외로 화면이 멈출 수 있다.
        Check(ui.stage.turns != null, "StageManager.turns");
        Check(ui.stage.turns.battle != null, "TurnManager.battle");
        Check(ui.stage.turns.hand != null, "TurnManager.hand");
        Check(ui.stage.mapView != null, "StageManager.mapView");
        Check(ui.stage.battleView != null, "StageManager.battleView");
        Check(ui.root != null && ui.titleScreen != null && ui.invitationScreen != null && ui.jobSelectScreen != null &&
              ui.actOpeningScreen != null && ui.settingsPanel != null && ui.quitConfirmPanel != null, "화면 참조");
        Check(ui.jobFrames.Length == 3, "직업 칸 3개");
        for (int i = 0; i < 3; i++)
        {
            var select = ui.jobFrames[i] != null ? ui.jobFrames[i].GetComponent<UnityEngine.UI.Button>() : null;
            Check(select != null && select.onClick.GetPersistentEventCount() == 1 &&
                  select.onClick.GetPersistentMethodName(0) == "SelectJob", "직업 칸 " + i + " → SelectJob");
        }
        Check(ui.jobName != null && ui.jobPassives != null && ui.startingDeckList != null && ui.confirmLabel != null &&
              ui.actOpeningDescription != null, "동적 글자 참조");
        Check(ui.root.transform.GetChild(ui.root.transform.childCount - 1).gameObject == ui.quitConfirmPanel &&
              ui.root.transform.GetChild(ui.root.transform.childCount - 2).gameObject == ui.settingsPanel, "공통 창이 가장 위에 그려짐");

        CheckButton(FindButton(ui.titleScreen, "NewGameButton"), "OnNewGame", "타이틀/새 게임");
        CheckButton(FindButton(ui.titleScreen, "SettingsButton"), "OpenSettings", "타이틀/설정");
        CheckButton(FindButton(ui.titleScreen, "QuitButton"), "OpenQuitConfirm", "타이틀/게임 종료");
        CheckButton(FindButton(ui.invitationScreen, "BackButton"), "OnBack", "초대장/뒤로");
        CheckButton(FindButton(ui.invitationScreen, "ContinueButton"), "OnInvitationContinue", "초대장/계속");
        CheckButton(FindButton(ui.jobSelectScreen, "SettingsButton"), "OpenSettings", "직업/설정");
        CheckButton(FindButton(ui.jobSelectScreen, "TitleButton"), "ShowTitle", "직업/타이틀");
        CheckButton(ui.confirmButton, "ConfirmJob", "직업/확정");
        CheckButton(FindButton(ui.actOpeningScreen, "ContinueButton"), "OnActOpeningContinue", "1막/지도로");
        CheckButton(FindButton(ui.settingsPanel, "Border/Box/CloseButton"), "CloseSettings", "설정/닫기");
        CheckButton(FindButton(ui.quitConfirmPanel, "Border/Box/ConfirmButton"), "ConfirmQuit", "종료/확인");
        CheckButton(FindButton(ui.quitConfirmPanel, "Border/Box/CancelButton"), "CancelQuit", "종료/취소");
        Debug.Log("PASS: 시작 화면 설치 1회, 직업 칸 3개·버튼 12개 연결, EventSystem 1개.");
    }

    [MenuItem("Tools/Frontend/Run Flow Check (Play Mode, Warrior)")]
    public static void Run()
    {
        Run(0);
    }

    // jobIndex: 0 전사, 1 마법사, 2 궁수
    // 동기 흐름 검사: 각 호출 직후 화면 상태를 단언하므로 커튼 전환을 즉시 실행으로 둔다. 끝나면 원래 값으로 되돌린다.
    public static void Run(int jobIndex)
    {
        bool savedCurtainDisable = CurtainTransition.GlobalDisable;
        CurtainTransition.GlobalDisable = true;
        try
        {
            RunCore(jobIndex);
        }
        finally
        {
            CurtainTransition.GlobalDisable = savedCurtainDisable;
        }
    }

    static void RunCore(int jobIndex)
    {
        Check(Application.isPlaying, "Play 상태에서 실행하세요.");
        Check(jobIndex >= 0 && jobIndex < 3, "jobIndex는 0~2");
        FrontendController ui = Object.FindAnyObjectByType<FrontendController>(FindObjectsInactive.Include);
        Check(ui != null, "FrontendController 없음");
        StageManager stage = ui.stage;
        MapNode map = ui.map;
        HandManager hand = stage.turns.hand;
        BattleContext battle = stage.turns.battle;
        Check(ui.CurrentScreen == FrontendController.Screen.Title && !ui.RunStarted, "Play 직후 타이틀 상태에서 실행하세요(새로 Play).");

        // 시작 시 자동 지도 생성 차단: 설정값이 꺼져 있고, 확정 전까지 방 객체가 바뀌지 않아야 한다.
        Check(!map.generateOnStart, "타이틀 표시 중 generateOnStart 비활성");
        Check(stage.CurrentRoom == null && !stage.RunCompleted, "모험 진행 상태 없음");
        List<RoomNode> roomsBefore = new List<RoomNode>(map.rooms);
        Deck deckBefore = ui.cardDatabase.CurrentDeck;
        int goldBefore = stage.run != null ? stage.run.Gold : 0;

        // 설정 열기/닫기: 열린 동안 다른 버튼 무시
        ui.OpenSettings();
        Check(ui.settingsPanel.activeSelf, "설정 열림");
        ui.OnNewGame();
        Check(ui.CurrentScreen == FrontendController.Screen.Title, "설정 열린 동안 새 게임 무시");
        ui.OpenQuitConfirm();
        Check(!ui.quitConfirmPanel.activeSelf, "설정 위에 종료창 중복 열림 없음");
        ui.CloseSettings();
        Check(!ui.settingsPanel.activeSelf, "설정 닫힘");

        // 종료 확인: 취소 / 확인(편집기에서는 Play를 멈추지 않도록 일시적으로 끔)
        ui.OpenQuitConfirm();
        Check(ui.quitConfirmPanel.activeSelf, "종료 확인창 열림");
        ui.CancelQuit();
        Check(!ui.quitConfirmPanel.activeSelf && !ui.QuitRequested, "종료 취소");
        bool savedStop = ui.stopPlayModeOnQuit;
        ui.stopPlayModeOnQuit = false;
        ui.ConfirmQuit();
        Check(!ui.QuitRequested, "창이 닫힌 상태의 종료 확인은 무시");
        ui.OpenQuitConfirm();
        ui.ConfirmQuit();
        ui.stopPlayModeOnQuit = savedStop;
        Check(ui.QuitRequested && !ui.quitConfirmPanel.activeSelf, "종료 확인 처리");

        // 타이틀 → 초대장 → 뒤로 → 타이틀
        ui.OnNewGame();
        Check(ui.CurrentScreen == FrontendController.Screen.Invitation && ui.invitationScreen.activeSelf && !ui.titleScreen.activeSelf, "초대장 화면");
        ui.OnBack();
        Check(ui.CurrentScreen == FrontendController.Screen.Title, "초대장 뒤로 → 타이틀");
        ui.OnNewGame();
        ui.OnInvitationContinue();
        Check(ui.CurrentScreen == FrontendController.Screen.JobSelect && ui.jobSelectScreen.activeSelf, "직업 선택 화면");

        // 선택 전 확정 불가
        Check(ui.SelectedJob == CharacterClass.None && !ui.confirmButton.interactable, "선택 전 확정 버튼 비활성");
        ui.ConfirmJob();
        Check(!ui.RunStarted && ui.CurrentScreen == FrontendController.Screen.JobSelect, "선택 전 확정 무시");

        // 직업 선택은 표시만 바꾼다
        CharacterClass[] jobs = { CharacterClass.Warrior, CharacterClass.Mage, CharacterClass.Archer };
        for (int i = 0; i < 3; i++)
        {
            ui.SelectJob(i);
            Check(ui.SelectedJob == jobs[i], "선택 직업 " + i);
            Check(ui.confirmButton.interactable, "선택 후 확정 버튼 활성");
            Check(ui.confirmLabel.text.StartsWith(FrontendController.JobDisplayName(jobs[i])), "확정 문구 " + i);
            Check(ui.startingDeckList.text.Contains("테스트 덱"), "테스트 덱 표시 " + i);
            Check(ui.jobPassives.text.Length > 0, "패시브 표시 " + i);
            Check(ui.jobFrames[i].color == ui.selectedFrameColor, "선택 테두리 " + i);
        }
        ui.SelectJob(5);
        Check(ui.SelectedJob == CharacterClass.Archer, "잘못된 번호 무시");
        Check(ui.cardDatabase.CurrentDeck == deckBefore, "선택만으로 덱 생성 없음");
        Check(stage.run == null || stage.run.Gold == goldBefore, "선택만으로 골드 변화 없음");
        Check(SameRooms(roomsBefore, map.rooms), "선택만으로 지도 재생성 없음");

        // 설정 열린 동안 선택/확정 무시
        ui.OpenSettings();
        ui.SelectJob(0);
        ui.ConfirmJob();
        Check(ui.SelectedJob == CharacterClass.Archer && !ui.RunStarted, "설정 열린 동안 선택·확정 무시");
        ui.CloseSettings();

        // 타이틀 버튼(뒤로) → 타이틀 → 다시 직업 선택: 선택 초기화, 모험 미생성
        ui.ShowTitle();
        Check(ui.CurrentScreen == FrontendController.Screen.Title && ui.titleScreen.activeSelf, "직업 → 타이틀");
        ui.OnNewGame();
        ui.OnInvitationContinue();
        Check(ui.SelectedJob == CharacterClass.None && !ui.confirmButton.interactable, "재진입 시 선택 초기화");
        ui.SelectJob(1);
        ui.OnBack(); // 코드 경로의 뒤로: 직업 → 초대장
        Check(ui.CurrentScreen == FrontendController.Screen.Invitation, "직업 뒤로 → 초대장");
        ui.OnInvitationContinue();
        Check(ui.SelectedJob == CharacterClass.None, "뒤로 후 선택 초기화");
        Check(SameRooms(roomsBefore, map.rooms) && ui.cardDatabase.CurrentDeck == deckBefore, "뒤로가기로 모험 미생성");

        // 확정: 한 번만 새 모험
        ui.SelectJob(jobIndex);
        ui.ConfirmJob();
        ui.ConfirmJob(); // 중복 클릭
        Check(ui.RunStarted && ui.RunsStarted == 1, "새 모험 1회만 생성");
        Check(!ui.confirmButton.interactable, "확정 뒤 버튼 비활성");
        Check(ui.CurrentScreen == FrontendController.Screen.ActOpening && ui.actOpeningScreen.activeSelf, "1막 개막 화면");
        string actText = ui.actOpeningDescription.text;
        Check(actText.Contains("체력 " + battle.Health.ToString("0.#") + "/" + battle.MaxHealth.ToString("0.#")), "1막 체력 = BattleContext 값");
        Check(string.IsNullOrEmpty(ui.healthTestNote) || actText.Contains(ui.healthTestNote), "1막 체력 테스트값 표기");
        Check(actText.Contains("(테스트 덱)"), "1막 테스트 덱 표기");
        Check(hand.SelectedJob == jobs[jobIndex], "선택 직업이 HandManager에 반영");
        Check(ui.cardDatabase.CurrentDeck != null && ui.cardDatabase.CurrentDeck != deckBefore, "새 덱 생성");
        Check(ui.cardDatabase.CurrentDeck.drawPile.Count == ExpectedDeckCount(ui.cardDatabase, jobs[jobIndex]), "시작 덱 장수 = CSV");
        Check(!SameRooms(roomsBefore, map.rooms) && map.rooms.Count > 0, "확정 시 새 지도 생성");
        Check(battle.Health == battle.MaxHealth && battle.Block == 0, "체력 초기화");
        Check(stage.run == null || stage.run.Gold == stage.run.startingGold, "골드 초기화");
        Check(stage.CurrentRoom == null && !stage.RunCompleted && map.currentRoom == null, "새 지도 진행 상태");
        int selectable = 0;
        foreach (RoomNode room in map.rooms) if (map.CanSelectRoom(room)) selectable++;
        Check(selectable == 1, "첫 방만 선택 가능");

        // 모험 시작 뒤 타이틀/선택 경로 차단
        List<RoomNode> roomsAfter = new List<RoomNode>(map.rooms);
        ui.ShowTitle();
        ui.SelectJob(0);
        Check(ui.CurrentScreen == FrontendController.Screen.ActOpening && hand.SelectedJob == jobs[jobIndex], "모험 시작 뒤 타이틀·재선택 차단");

        // 1막 개막 → 지도
        ui.OnActOpeningContinue();
        Check(ui.CurrentScreen == FrontendController.Screen.Map && !ui.root.activeSelf, "시작 화면 닫힘");
        Check(stage.mapView.activeSelf && !stage.battleView.activeSelf, "기존 지도 표시");
        Check(SameRooms(roomsAfter, map.rooms) && ui.RunsStarted == 1, "지도 전환 시 추가 생성 없음");
        ui.OpenSettings();
        Check(!ui.settingsPanel.activeSelf, "지도에서는 시작 화면 설정창 열리지 않음");
        Debug.Log("PASS: 시작 화면 흐름 (" + FrontendController.JobDisplayName(jobs[jobIndex]) + ") — 설정/종료/뒤로/선택/확정 1회/지도 진입.");
    }

    static bool SameRooms(List<RoomNode> a, List<RoomNode> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }

    static int ExpectedDeckCount(CardDatabase database, CharacterClass job)
    {
        int total = 0;
        foreach (StartingDeckEntry entry in database.startingDeckEntries)
            if (entry.characterClass == job) total += entry.count;
        return total;
    }
}
#endif
