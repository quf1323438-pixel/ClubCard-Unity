using System.Collections.Generic;
using UnityEngine;

// 시작 화면 흐름만 담당한다: 타이틀 → 도입/초대장 → 직업 선택 → 1막 개막 → 기존 지도.
// 새 모험 데이터는 직업 확정 버튼에서만 StageManager.StartNewRun(job)으로 만든다.
// 전투·카드·지도 규칙은 여기서 계산하지 않는다.
// 커튼 전환(CurtainTransition): 전체 화면이 바뀌는 모든 버튼 전환 — 타이틀→초대장, 초대장→직업 선택,
// 뒤로(직업 선택→초대장, 초대장→타이틀), 직업 확정→1막 개막(새 모험 생성 포함), 1막 개막→지도.
// 직업 고르기(하이라이트)·설정/종료 확인 창 열기/닫기·최초 Start 표시는 커튼 없이 즉시.
// Figma 원문 미확인 → 사용자 명시 요구 기준 PM 적용 결정(2026-12-07).
public class FrontendController : MonoBehaviour
{
    public enum Screen { Title, Invitation, JobSelect, ActOpening, Map }

    [Header("기존 시스템")]
    public StageManager stage;
    public MapNode map;
    public CardDatabase cardDatabase;

    [Header("화면")]
    public GameObject root;
    public GameObject titleScreen;
    public GameObject invitationScreen;
    public GameObject jobSelectScreen;
    public GameObject actOpeningScreen;
    public GameObject settingsPanel;
    public GameObject quitConfirmPanel;

    [Header("직업 선택")]
    public UnityEngine.UI.Image[] jobFrames = new UnityEngine.UI.Image[3];
    public TMPro.TMP_Text jobName;
    public TMPro.TMP_Text jobPassives;
    public TMPro.TMP_Text startingDeckList;
    public UnityEngine.UI.Button confirmButton;
    public TMPro.TMP_Text confirmLabel;

    [Header("1막 개막")]
    public TMPro.TMP_Text actOpeningDescription;

    [Header("테스트 설정")]
    // 체크를 끄면 이전처럼 지도에서 바로 시작한다(지도 단독 테스트용).
    public bool showTitleOnStart = true;
    // 편집기에서 종료 확인 시 Play를 멈출지. 끄면 로그만 남겨 흐름 검사를 이어갈 수 있다.
    public bool stopPlayModeOnQuit = false;
    public Color selectedFrameColor = new Color(0.95f, 0.75f, 0.3f);
    public Color normalFrameColor = new Color(0.45f, 0.33f, 0.2f);
    // 패시브 설명 아래 표시하는 상태 문구. 전투 담당의 패시브 연결 상태에 맞춰 Inspector에서 바꾼다.
    [TextArea] public string passiveStatusNote = "";
    // 1막 개막 체력 줄 뒤에 붙는 표기. 직업별 최종 HP가 확정되면 비운다.
    public string healthTestNote = "";

    public Screen CurrentScreen { get; private set; } = Screen.Map;
    public CharacterClass SelectedJob { get; private set; } = CharacterClass.None;
    public bool RunStarted { get; private set; }
    public int RunsStarted { get; private set; }
    public bool QuitRequested { get; private set; }

    static readonly CharacterClass[] Jobs = { CharacterClass.Warrior, CharacterClass.Mage, CharacterClass.Archer };

    void Awake()
    {
        // MapNode.Start보다 먼저 실행된다. 타이틀을 보여줄 때는 지도를 자동 생성하지 않는다.
        if (showTitleOnStart && map != null) map.generateOnStart = false;
    }

    void Start()
    {
        if (showTitleOnStart) ShowTitle();
        else ShowScreen(Screen.Map);
    }

    // ── 화면 전환 ──────────────────────────────────────────

    public void ShowTitle()
    {
        if (RunStarted) return; // 진행 중인 모험 위에서 타이틀로 되돌아가지 않는다.
        SelectedJob = CharacterClass.None;
        ShowScreen(Screen.Title);
    }

    public void OnNewGame()
    {
        if (CurrentScreen != Screen.Title || IsOverlayOpen() || CurtainTransition.IsBusyAny) return;
        CurtainTransition.Request(this, () => { if (CurrentScreen == Screen.Title) ShowScreen(Screen.Invitation); }, null, "타이틀→초대장");
    }

    public void OnInvitationContinue()
    {
        if (CurrentScreen != Screen.Invitation || CurtainTransition.IsBusyAny) return;
        CurtainTransition.Request(this, () =>
        {
            if (CurrentScreen != Screen.Invitation) return;
            SelectedJob = CharacterClass.None;
            ShowScreen(Screen.JobSelect);
        }, null, "초대장→직업 선택");
    }

    // 뒤로가기: 모험 데이터를 만들거나 바꾸지 않는다.
    public void OnBack()
    {
        if (IsOverlayOpen() || CurtainTransition.IsBusyAny) return;
        Screen from = CurrentScreen;
        if (from != Screen.JobSelect && from != Screen.Invitation) return;
        CurtainTransition.Request(this, () =>
        {
            // 닫히는 동안 화면이 바뀌었으면(다른 경로) 아무것도 하지 않는다.
            if (CurrentScreen != from) return;
            if (from == Screen.JobSelect) ShowScreen(Screen.Invitation);
            else ShowTitle();
        }, null, from == Screen.JobSelect ? "직업 선택→초대장" : "초대장→타이틀");
    }

    // 직업 선택: 표시만 바꾼다. 확정 전에는 덱·체력·지도가 바뀌지 않는다.
    public void SelectJob(int index)
    {
        if (CurrentScreen != Screen.JobSelect || RunStarted || IsOverlayOpen() || CurtainTransition.IsBusyAny) return;
        if (index < 0 || index >= Jobs.Length) return;
        SelectedJob = Jobs[index];
        RefreshJobSelect();
    }

    // 직업 확정: 유일한 새 모험 생성 지점. 중복 클릭은 RunStarted로 요청 시점에 막는다.
    // 커튼이 완전히 닫힌 뒤 새 모험 생성(StageManager.StartNewRun, 같은 가림 구간에서 즉시 실행)과 1막 표시를 1회.
    // 교체 전에 취소/복구되면 RunStarted를 되돌려 다시 확정할 수 있게 한다.
    public void ConfirmJob()
    {
        if (CurrentScreen != Screen.JobSelect || RunStarted || IsOverlayOpen() || CurtainTransition.IsBusyAny) return;
        if (SelectedJob == CharacterClass.None || stage == null) return;
        RunStarted = true;
        if (confirmButton != null) confirmButton.interactable = false;
        CharacterClass job = SelectedJob;
        bool accepted = CurtainTransition.Request(this, () => ConfirmJobNow(job), ran =>
        {
            if (!ran) RollbackConfirm();
        }, "직업 확정→1막");
        if (!accepted) RollbackConfirm();
    }

    void ConfirmJobNow(CharacterClass job)
    {
        stage.StartNewRun(job);
        RunsStarted++;
        if (actOpeningDescription != null) actOpeningDescription.text = BuildActOpeningText();
        ShowScreen(Screen.ActOpening);
    }

    void RollbackConfirm()
    {
        if (CurrentScreen != Screen.JobSelect) return;
        RunStarted = false;
        RefreshJobSelect();
    }

    public void OnActOpeningContinue()
    {
        if (CurrentScreen != Screen.ActOpening || CurtainTransition.IsBusyAny) return;
        CurtainTransition.Request(this, () => { if (CurrentScreen == Screen.ActOpening) ShowScreen(Screen.Map); }, null, "1막→지도");
    }

    // ── 설정 / 종료 확인 ─────────────────────────────────────

    public void OpenSettings()
    {
        if (CurrentScreen == Screen.Map || IsOverlayOpen() || CurtainTransition.IsBusyAny) return;
        SetActive(settingsPanel, true);
    }

    public void CloseSettings()
    {
        SetActive(settingsPanel, false);
    }

    public void OpenQuitConfirm()
    {
        if (CurrentScreen != Screen.Title || IsOverlayOpen() || CurtainTransition.IsBusyAny) return;
        SetActive(quitConfirmPanel, true);
    }

    public void CancelQuit()
    {
        SetActive(quitConfirmPanel, false);
    }

    public void ConfirmQuit()
    {
        if (quitConfirmPanel == null || !quitConfirmPanel.activeSelf) return;
        SetActive(quitConfirmPanel, false);
        QuitRequested = true;
#if UNITY_EDITOR
        Debug.Log("게임 종료 요청 (편집기에서는 stopPlayModeOnQuit이 켜져 있을 때만 Play를 멈춘다)");
        if (stopPlayModeOnQuit) UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    public bool IsOverlayOpen()
    {
        return (settingsPanel != null && settingsPanel.activeSelf) ||
               (quitConfirmPanel != null && quitConfirmPanel.activeSelf);
    }

    // ── 표시 ───────────────────────────────────────────────

    void ShowScreen(Screen screen)
    {
        CurrentScreen = screen;
        SetActive(settingsPanel, false);
        SetActive(quitConfirmPanel, false);
        SetActive(titleScreen, screen == Screen.Title);
        SetActive(invitationScreen, screen == Screen.Invitation);
        SetActive(jobSelectScreen, screen == Screen.JobSelect);
        SetActive(actOpeningScreen, screen == Screen.ActOpening);
        // 지도 화면에서는 시작 화면 캔버스 전체를 꺼서 지도 클릭을 막지 않는다.
        SetActive(root, screen != Screen.Map);
        if (screen == Screen.JobSelect) RefreshJobSelect();
    }

    void RefreshJobSelect()
    {
        for (int i = 0; i < jobFrames.Length; i++)
        {
            if (jobFrames[i] == null) continue;
            jobFrames[i].color = Jobs[i] == SelectedJob ? selectedFrameColor : normalFrameColor;
        }
        bool chosen = SelectedJob != CharacterClass.None;
        if (jobName != null) jobName.text = chosen ? JobDisplayName(SelectedJob) : "직업을 선택하세요";
        if (jobPassives != null)
            jobPassives.text = chosen ? JobPassiveText(SelectedJob) + (string.IsNullOrEmpty(passiveStatusNote) ? "" : "\n<size=75%>" + passiveStatusNote + "</size>")
                                      : "왼쪽에서 직업을 고르면 패시브와 시작 덱이 표시됩니다.";
        if (startingDeckList != null) startingDeckList.text = chosen ? BuildStartingDeckText(SelectedJob) : "";
        if (confirmButton != null) confirmButton.interactable = chosen && !RunStarted;
        if (confirmLabel != null) confirmLabel.text = chosen ? JobDisplayName(SelectedJob) + "로 시작" : "직업을 선택하세요";
    }

    string BuildActOpeningText()
    {
        string text = JobDisplayName(SelectedJob) + "의 무대가 열립니다.\n\n";
        if (cardDatabase != null && cardDatabase.CurrentDeck != null)
            text += "시작 덱 " + cardDatabase.CurrentDeck.drawPile.Count + "장을 받았습니다.\n";
        // 체력은 BattleContext가 정한 실제 값을 그대로 보여준다(직업별 수치는 전투 담당 소관).
        if (stage != null && stage.turns != null && stage.turns.battle != null)
        {
            text += "체력 " + stage.turns.battle.Health.ToString("0.#") + "/" + stage.turns.battle.MaxHealth.ToString("0.#");
            if (!string.IsNullOrEmpty(healthTestNote)) text += " <size=75%>" + healthTestNote + "</size>";
        }
        return text;
    }

    // 현재 StartingDeck.csv의 테스트 구성을 그대로 읽어 보여준다.
    public string BuildStartingDeckText(CharacterClass job)
    {
        if (cardDatabase == null) return "시작 덱 정보를 읽을 수 없습니다.";
        cardDatabase.LoadData();
        List<string> lines = new List<string>();
        int total = 0;
        for (int i = 0; i < cardDatabase.startingDeckEntries.Count; i++)
        {
            StartingDeckEntry entry = cardDatabase.startingDeckEntries[i];
            if (entry.characterClass != job) continue;
            CardDefinition card = cardDatabase.FindCard(entry.cardId);
            string cardName = card != null ? card.cardName : entry.cardId;
            lines.Add(entry.cardId + "  " + cardName + (entry.count > 1 ? " ×" + entry.count : ""));
            total += entry.count;
        }
        return "<b>시작 덱 " + total + "장</b>\n" + string.Join("\n", lines);
    }

    public static string JobDisplayName(CharacterClass job)
    {
        switch (job)
        {
            case CharacterClass.Warrior: return "전사";
            case CharacterClass.Mage: return "마법사";
            case CharacterClass.Archer: return "궁수";
        }
        return "";
    }

    // Figma 210:2 / 214:2 / 217:2 요약(PLAYER_MONSTER_START_FLOW_SPEC 2절). 미확정 수치는 표시하지 않는다.
    public static string JobPassiveText(CharacterClass job)
    {
        switch (job)
        {
            case CharacterClass.Warrior:
                return "<b>기세 몰아치기</b> 직업 카드 사용 시 기세를 쌓아 피해를 높이고, 피격 시 기세로 피해를 줄입니다.\n" +
                       "<b>전투의 함성</b> 턴의 마지막 카드에 따라 반격 준비 또는 방어도를 얻습니다.\n" +
                       "<b>압박</b> 같은 대상에게 연계 1→2→3 완성 시 추가 브레이크.";
            case CharacterClass.Mage:
                return "<b>주문 취급</b> 모든 마법사 카드를 주문으로 취급합니다.\n" +
                       "<b>주문 폭풍</b> 한 턴의 3·6·9번째 주문마다 모든 적에게 피해(턴당 최대 3회).\n" +
                       "<b>마법 준비</b> 손에 남은 주문을 다음 턴 0코스트로 준비합니다.\n" +
                       "<b>피로 맺힌 주문</b> 마나가 부족하면 체력으로 시전(턴당 2회).";
            case CharacterClass.Archer:
                return "<b>처형</b> 공격 후 보스가 아닌 대상의 체력이 5 이하이면 처형합니다.\n" +
                       "<b>사냥감 조준</b> 턴 시작마다 조준 카드를 받고, 사냥감은 치명타를 더 쉽게 받습니다.\n" +
                       "<b>사냥꾼의 눈</b> 모든 피해가 치명타 가능, 치명타 확률 증가.";
        }
        return "";
    }

    static void SetActive(GameObject target, bool active)
    {
        if (target != null && target.activeSelf != active) target.SetActive(active);
    }
}
