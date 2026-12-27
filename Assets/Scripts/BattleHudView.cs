using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// 전투 상단 HUD(막·웨이브·턴 마키·골드·소품·마나·더미·큐시트·턴 종료)와 HUD 모달을 표시한다.
// - 표시 전용이다. 턴·연계·마나 규칙을 계산하지 않고 TurnManager/BattleContext/HandManager/CardEffectResolver/RunData의 현재 값을 읽는다.
// - 값이 바뀐 항목만 갱신한다. 매 프레임 Find/GetComponent/리소스 로드를 하지 않는다.
// - 모달(더미 목록·설정·알림)은 Overlay 캔버스(sortingOrder 높음)에 띄우고 전체 화면 Blocker로 뒤쪽 카드/버튼 입력을 막는다.
// - HUD는 화면 공간 UI다. 카메라 클로즈업이 생기면 SetHudVisible로 한 곳에서 숨김/복구한다.
public class BattleHudView : MonoBehaviour
{
    [Header("전투 상태 (읽기 전용 연결)")]
    public TurnManager turns;
    public BattleContext battle;
    public HandManager hand;
    public CardDatabase database;
    public CardEffectResolver effects;
    public RunData run;
    public BattleUI ui;
    // 무대 담당의 연출 계약. PresentationLocked/HudVisible과 변경 이벤트를 읽기만 한다.
    public BattleStageView stage;

    [Header("상단 막/장소/턴")]
    public string actName = "제1막";
    public string locationName = "폐극장";
    public TMP_Text actLabel;
    public TMP_Text locationLabel;
    public TMP_Text turnMarquee;
    public Image marqueeFrame;
    public Color marqueePlayerColor = new Color(0.12f, 0.25f, 0.2f);
    public Color marqueeMonsterColor = new Color(0.36f, 0.1f, 0.1f);

    [Header("골드 / 지도 / 설정")]
    public TMP_Text goldLabel;
    public Button mapButton;
    public Button settingsButton;
    [TextArea] public string mapDisabledReason = "전투 중에는 지도를 열 수 없습니다.\n전투가 끝나면 지도로 돌아갑니다.";
    // 설정은 기존 FrontendController.settingsPanel을 그대로 빌려 쓴다. 비어 있으면 안내만 띄운다.
    public GameObject settingsPanel;

    [Header("무대 소품 (보유한 것만 표시)")]
    public RectTransform propRoot;
    public GameObject propIconTemplate;
    public TMP_Text propEmptyLabel;
    // StageProp 열거형 순서. 원본 아이콘 확보 시 Inspector에서 교체한다. 비어 있으면 글자 아이콘을 쓴다.
    public Sprite[] propIcons = new Sprite[7];
    public float propIconSize = 76f;
    public float propSpacing = 8f;

    [Header("마나 · 조명")]
    public TMP_Text manaLabel;
    public RectTransform manaPipRoot;
    public Image manaPipTemplate;
    public float manaPipSpacing = 18f;
    public Color manaPipOn = new Color(1f, 0.86f, 0.45f);
    public Color manaPipOff = new Color(0.28f, 0.3f, 0.42f);

    [Header("더미")]
    public TMP_Text drawCountLabel;
    public TMP_Text discardCountLabel;
    public TMP_Text exhaustCountLabel;
    public Button drawButton;
    public Button discardButton;
    public Button exhaustButton;

    [Header("큐시트 · 연계")]
    public Image[] cueSteps = new Image[3];
    public TMP_Text cueStatus;
    public Color cueDone = new Color(0.2f, 0.42f, 0.3f);
    public Color cueNext = new Color(0.78f, 0.6f, 0.25f);
    public Color cueIdle = new Color(0.25f, 0.3f, 0.28f);

    [Header("직업 패시브 상태 (실제 값, 툴팁에 설명)")]
    public TMP_Text passiveLabel;
    public GameObject passiveChip;
    [Tooltip("직업 패시브 표시(가면 아이콘+상태 글자). 현재 숨김(2026-12-14).")]
    public bool showPassiveChip = false;

    [Header("턴 종료 티켓")]
    public Button endTurnButton;
    public CanvasGroup endTurnGroup;
    public TMP_Text endTurnNumber;
    public TMP_Text endTurnHint;

    [Header("모달")]
    public RectTransform overlayRoot;
    public Canvas modalCanvas;
    public Canvas resultCanvas;
    public GameObject modalBlocker;
    public GameObject pileModal;
    public TMP_Text pileTitle;
    public TMP_Text pileList;
    public ScrollRect pileScroll;
    public GameObject noticeModal;
    public TMP_Text noticeTitle;
    public TMP_Text noticeBody;

    [Header("툴팁")]
    public RectTransform tooltip;
    public TMP_Text tooltipText;
    public float tooltipWidth = 320f;

    [Header("HUD 전체 (클로즈업 연출 시 숨김)")]
    public CanvasGroup hudGroup;
    public GameObject devPanel;

    public enum PileKind { None, Draw, Discard, Exhaust }
    public PileKind OpenPile { get; private set; }
    public bool IsModalOpen
    {
        get
        {
            return (pileModal != null && pileModal.activeSelf) || settingsOpen ||
                   (noticeModal != null && noticeModal.activeSelf);
        }
    }

    // 소품 이름은 StagePropEffects.GetName, 효과 설명은 CARD_ENHANCEMENT_RULES 표시용 문구.
    static readonly string[] PropDescriptions = {
        "매 턴 처음으로 올바르게 연계한 2번 카드 사용 시 방어도 +2.",
        "적 브레이크가 100에 도달할 때 다른 살아 있는 적 모두 피해 2.",
        "전투당 처음으로 실제 1→2→3 연계 완성 시 마나 +1.",
        "첫 플레이어 턴에 추가 드로우 1.",
        "매 턴 처음으로 공격 카드 피해가 적 방어도에 전부 막히면 그 적 브레이크 +2.",
        "직전 턴에 직접 사용한 카드가 정확히 3장이면 이번 턴 시작 시 마나 +1.",
        "전투당 처음 적 처치 후 다음 몬스터 턴 동안 은신(받는 피해 0).",
    };
    static readonly string[] PropShortNames = { "장갑", "방울", "팻말", "반쪽표", "나무칼", "큐시트", "연막" };

    // 값 변화 감지용 캐시
    int lastTurn = -1, lastWave = -1, lastWaveCount = -1, lastPhase = -1;
    int lastGold = int.MinValue, lastMana = -1, lastMaxMana = -1;
    int lastDraw = -1, lastDiscard = -1, lastExhaust = -1, lastChain = -1, lastPropSignature = -1;
    int lastEndTurnState = -1;
    int lastPassiveSignature = int.MinValue;
    bool settingsOpen;
    bool handBlockApplied;
    Transform settingsHomeParent;
    int settingsHomeIndex;
    readonly List<GameObject> propIconsShown = new List<GameObject>();
    readonly List<Image> manaPips = new List<Image>();
    readonly StringBuilder builder = new StringBuilder();

    void Awake()
    {
        if (propIconTemplate != null) propIconTemplate.SetActive(false);
        if (manaPipTemplate != null) manaPipTemplate.gameObject.SetActive(false);
        if (mapButton != null)
        {
            mapButton.interactable = false;
            AddHover(mapButton.gameObject, () => mapDisabledReason);
        }
        if (settingsButton != null) settingsButton.onClick.AddListener(OpenSettings);
        if (drawButton != null) drawButton.onClick.AddListener(() => OpenPileModal(PileKind.Draw));
        if (discardButton != null) discardButton.onClick.AddListener(() => OpenPileModal(PileKind.Discard));
        if (exhaustButton != null) exhaustButton.onClick.AddListener(() => OpenPileModal(PileKind.Exhaust));
        if (passiveChip != null) AddHover(passiveChip, PassiveTooltip);
        HideTooltip();
        CloseAllModals();
    }

    void OnEnable()
    {
        EnsureCanvasSorting();
        ForceRefresh();
        if (stage != null)
        {
            stage.HudVisibilityChanged += ApplyHudVisible;
            stage.PresentationLockChanged += OnPresentationLock;
            ApplyHudVisible(stage.HudVisible);
            if (stage.PresentationLocked) OnPresentationLock(true);
        }
    }

    void OnDisable()
    {
        if (stage != null)
        {
            stage.HudVisibilityChanged -= ApplyHudVisible;
            stage.PresentationLockChanged -= OnPresentationLock;
        }
        // 전투 화면이 꺼지면 빌려온 설정창을 원래 자리로 돌려놓는다.
        CloseAllModals();
        HideTooltip();
        // 꺼진 HUD가 손패 입력을 막은 채 남지 않게 반드시 해제한다.
        if (hand != null) hand.SetInputBlocked(false);
        handBlockApplied = false;
    }

    // HandManager.InputBlocked의 유일한 기록자. 모달·연출 잠금·HUD 숨김 중이면 카드 드래그/사용/턴 종료 요청을 막는다.
    // HandManager.CanUseCards가 첫 줄에서 검사하므로 CardDrag·CardDrop→UseCard·TurnManager.RequestEndPlayerTurn이 함께 막힌다.
    public bool WantsInputBlocked
    {
        get { return IsModalOpen || !HudVisible || (stage != null && stage.PresentationLocked); }
    }

    void SyncHandBlock()
    {
        if (hand == null) return;
        bool blocked = isActiveAndEnabled && WantsInputBlocked;
        if (blocked == handBlockApplied && hand.InputBlocked == blocked) return;
        handBlockApplied = blocked;
        hand.SetInputBlocked(blocked);
    }

    // 턴 종료 버튼·Space가 함께 쓰는 HUD 쪽 허용 조건: 모달이 없고 연출 잠금이 아니며 HUD가 보일 때.
    public bool InputAllowed
    {
        get { return !IsModalOpen && HudVisible && (stage == null || !stage.PresentationLocked); }
    }

    void OnPresentationLock(bool locked)
    {
        if (locked)
        {
            HideTooltip();
            CloseAllModals();
        }
        SyncHandBlock();
    }

    public void ForceRefresh()
    {
        lastTurn = lastWave = lastWaveCount = lastPhase = -1;
        lastGold = int.MinValue;
        lastMana = lastMaxMana = lastDraw = lastDiscard = lastExhaust = lastChain = lastPropSignature = lastEndTurnState = -1;
        lastPassiveSignature = int.MinValue;
    }

    void Update()
    {
        if (turns == null || battle == null || hand == null) return;

        // 설정창 자체 닫기 버튼(FrontendController.CloseSettings)으로 닫혀도 원래 자리로 복구한다.
        if (settingsOpen && (settingsPanel == null || !settingsPanel.activeSelf)) RestoreSettingsPanel();
        // 결과 창이 뜨면 HUD 모달은 닫는다(결과 UI를 가리지 않게).
        if (IsModalOpen && !turns.IsBattleRunning && ui != null && ui.resultPanel != null && ui.resultPanel.activeSelf)
            CloseAllModals();

        RefreshTopBar();
        RefreshGold();
        RefreshProps();
        RefreshMana();
        RefreshPiles();
        RefreshCueSheet();
        RefreshPassive();
        RefreshEndTurn();
        // 이벤트를 놓친 경우(외부에서 SetInputBlocked 호출 등)도 다음 프레임에 보정한다. 값이 같으면 아무것도 안 한다.
        SyncHandBlock();
    }

    // ── 상단 ───────────────────────────────────────────────

    void RefreshTopBar()
    {
        int wave = turns.WaveIndex, count = turns.WaveCount;
        if (wave != lastWave || count != lastWaveCount)
        {
            lastWave = wave;
            lastWaveCount = count;
            if (actLabel != null) actLabel.text = actName;
            if (locationLabel != null)
                locationLabel.text = locationName + " · " + (wave + 1) + "라운드" + (count > 1 ? " <size=75%>/ " + count + "</size>" : "");
        }
        // 0 종료, 1 플레이어, 2 드로우, 3 몬스터
        int phase = !turns.IsBattleRunning ? 0 : hand.CurrentTurn != BattleTurn.Player ? 3 : hand.IsDrawing ? 2 : 1;
        if (phase == lastPhase && turns.TurnNumber == lastTurn) return;
        lastPhase = phase;
        lastTurn = turns.TurnNumber;
        if (turnMarquee != null)
        {
            switch (phase)
            {
                case 0: turnMarquee.text = "막간"; break;
                case 1: turnMarquee.text = "플레이어 턴 · " + lastTurn; break;
                case 2: turnMarquee.text = "카드 뽑는 중 · " + lastTurn; break;
                default: turnMarquee.text = "몬스터 턴 · " + lastTurn; break;
            }
        }
        if (marqueeFrame != null) marqueeFrame.color = phase == 3 ? marqueeMonsterColor : marqueePlayerColor;
    }

    void RefreshGold()
    {
        int gold = run != null ? run.Gold : 0;
        if (gold == lastGold) return;
        lastGold = gold;
        if (goldLabel != null) goldLabel.text = run != null ? "골드  <size=125%><b>" + gold + "</b></size>" : "골드  -";
    }

    // ── 무대 소품 ──────────────────────────────────────────

    void RefreshProps()
    {
        if (effects == null || propRoot == null) return;
        List<StageProp> owned = effects.stageProps.owned;
        int signature = owned.Count;
        for (int i = 0; i < owned.Count; i++) signature = signature * 31 + (int)owned[i] + 1;
        if (signature == lastPropSignature) return;
        lastPropSignature = signature;

        // 아이콘 오브젝트는 필요한 만큼만 만들고 재사용한다.
        while (propIconsShown.Count < owned.Count && propIconTemplate != null)
        {
            GameObject icon = Instantiate(propIconTemplate, propRoot);
            int index = propIconsShown.Count;
            AddHover(icon, () => PropTooltip(index));
            propIconsShown.Add(icon);
        }
        // 보유량이 바 폭을 넘으면 아이콘을 줄여 한 줄에 모두 담는다.
        float width = propRoot.rect.width;
        float size = propIconSize;
        if (owned.Count > 0)
            size = Mathf.Min(propIconSize, (width - propSpacing * (owned.Count + 1)) / owned.Count);
        float x = -width / 2 + propSpacing + size / 2;
        for (int i = 0; i < propIconsShown.Count; i++)
        {
            GameObject icon = propIconsShown[i];
            bool show = i < owned.Count;
            icon.SetActive(show);
            if (!show) continue;
            RectTransform rect = (RectTransform)icon.transform;
            rect.sizeDelta = new Vector2(size, size);
            rect.anchoredPosition = new Vector2(x + i * (size + propSpacing), 0);
            int prop = (int)owned[i];
            Transform artChild = icon.transform.Find("Art");
            Image art = artChild != null ? artChild.GetComponent<Image>() : null;
            TMP_Text text = icon.GetComponentInChildren<TMP_Text>(true);
            Sprite sprite = prop < propIcons.Length ? propIcons[prop] : null;
            if (art != null)
            {
                art.sprite = sprite;
                art.enabled = sprite != null;
            }
            if (text != null)
            {
                text.gameObject.SetActive(sprite == null);
                text.text = prop < PropShortNames.Length ? PropShortNames[prop] : "?";
            }
        }
        if (propEmptyLabel != null) propEmptyLabel.gameObject.SetActive(owned.Count == 0);
    }

    string PropTooltip(int index)
    {
        if (effects == null || index >= effects.stageProps.owned.Count) return null;
        StageProp prop = effects.stageProps.owned[index];
        int i = (int)prop;
        string description = i < PropDescriptions.Length ? PropDescriptions[i] : "";
        return "<b>" + StagePropEffects.GetName(prop) + "</b>\n<size=85%>" + description + "</size>";
    }

    // ── 마나 ───────────────────────────────────────────────

    void RefreshMana()
    {
        int mana = battle.Mana, max = battle.maxMana;
        if (mana == lastMana && max == lastMaxMana) return;
        lastMana = mana;
        lastMaxMana = max;
        if (manaLabel != null) manaLabel.text = mana + " / " + max;
        if (manaPipRoot == null || manaPipTemplate == null) return;
        while (manaPips.Count < max)
        {
            Image pip = Instantiate(manaPipTemplate, manaPipRoot);
            manaPips.Add(pip);
        }
        float start = -(max - 1) * manaPipSpacing / 2f;
        for (int i = 0; i < manaPips.Count; i++)
        {
            bool show = i < max;
            manaPips[i].gameObject.SetActive(show);
            if (!show) continue;
            manaPips[i].rectTransform.anchoredPosition = new Vector2(start + i * manaPipSpacing, 0);
            manaPips[i].color = i < mana ? manaPipOn : manaPipOff;
        }
    }

    // ── 더미 ───────────────────────────────────────────────

    void RefreshPiles()
    {
        Deck deck = database != null ? database.CurrentDeck : null;
        int draw = deck != null ? deck.drawPile.Count : 0;
        int discard = deck != null ? deck.discardPile.Count : 0;
        int exhaust = deck != null ? deck.exhaustPile.Count : 0;
        if (draw == lastDraw && discard == lastDiscard && exhaust == lastExhaust) return;
        lastDraw = draw;
        lastDiscard = discard;
        lastExhaust = exhaust;
        if (drawCountLabel != null) drawCountLabel.text = draw.ToString();
        if (discardCountLabel != null) discardCountLabel.text = discard.ToString();
        if (exhaustCountLabel != null) exhaustCountLabel.text = exhaust.ToString();
        // 열려 있는 더미 목록은 몬스터 턴 중 변화도 반영한다.
        if (OpenPile != PileKind.None) FillPileList(OpenPile);
    }

    // ── 큐시트 ─────────────────────────────────────────────

    void RefreshCueSheet()
    {
        // 연계 판정은 CardEffectResolver가 한다. 화면은 NextChainStep만 읽는다. 플레이어 턴이 아니면 0.
        int next = effects != null && turns.IsBattleRunning && hand.CurrentTurn == BattleTurn.Player ? effects.NextChainStep : 0;
        int current = effects != null && next != 0 ? effects.CurrentChainStep : 0;
        int signature = next + current * 4;
        if (signature == lastChain) return;
        lastChain = signature;
        for (int i = 0; i < cueSteps.Length; i++)
        {
            if (cueSteps[i] == null) continue;
            int step = i + 1;
            cueSteps[i].color = next == 0 ? cueIdle : step <= current ? cueDone : step == next ? cueNext : cueIdle;
        }
        if (cueStatus == null) return;
        if (next == 0) cueStatus.text = "막간 · 다음 플레이어 턴에 연계 시작";
        else if (current == 3) cueStatus.text = "현재 큐 3 · 다음 연계 1번 카드 대기";
        else if (next == 1) cueStatus.text = "연계 대기 · 1번 카드로 시작";
        else cueStatus.text = "현재 큐 " + (next - 1) + " · 다음 연계 " + next + "번 카드 대기";
    }

    // ── 직업 패시브 ────────────────────────────────────────

    void RefreshPassive()
    {
        if (passiveLabel == null || effects == null) return;
        PlayerPassives p = effects.passives;
        CharacterClass job = hand.SelectedJob;
        BattleMonster prey = effects.prey as BattleMonster;
        bool preyAlive = prey != null && prey.Health > 0;
        int signature = (int)job;
        switch (job)
        {
            case CharacterClass.Warrior: signature = signature * 397 + effects.momentum * 2 + (p.battleCryReady ? 1 : 0); break;
            case CharacterClass.Mage: signature = (signature * 397 + p.spellsThisTurn) * 31 + p.bloodCastsThisTurn * 7 + p.bloodCastPerTurn; break;
            case CharacterClass.Archer: signature = signature * 397 + (preyAlive ? prey.GetInstanceID() : 0); break;
        }
        if (signature == lastPassiveSignature) return;
        lastPassiveSignature = signature;
        string name = FrontendController.JobDisplayName(job);
        string state = "";
        switch (job)
        {
            case CharacterClass.Warrior:
                state = "기세 " + effects.momentum + (p.battleCryReady ? " · 반격 준비" : "");
                break;
            case CharacterClass.Mage:
                state = "주문 " + p.spellsThisTurn + " · 피의 주문 " + p.bloodCastsThisTurn + "/" + p.bloodCastPerTurn;
                break;
            case CharacterClass.Archer:
                state = "사냥감 " + (preyAlive ? prey.monsterName : "없음");
                break;
        }
        passiveLabel.text = name.Length > 0 ? "<size=80%>" + name + " 패시브</size>\n" + state : "";
        if (passiveChip != null) passiveChip.SetActive(showPassiveChip && name.Length > 0);
    }

    string PassiveTooltip()
    {
        return hand != null ? FrontendController.JobPassiveText(hand.SelectedJob) : null;
    }

    // ── 턴 종료 ────────────────────────────────────────────

    void RefreshEndTurn()
    {
        bool ready = ui != null && ui.CanEndTurn();
        // 0 종료, 1 사용 가능, 2 드로우, 3 몬스터
        int state = !turns.IsBattleRunning ? 0 : !InputAllowed ? 4 : ready ? 1 : hand.CurrentTurn == BattleTurn.Player ? 2 : 3;
        if (state != lastEndTurnState)
        {
            lastEndTurnState = state;
            if (endTurnGroup != null) endTurnGroup.alpha = state == 1 ? 1f : 0.6f;
            if (endTurnHint != null)
                endTurnHint.text = state == 1 ? "SPACE" : state == 2 ? "카드 뽑는 중" : state == 3 ? "몬스터 턴" : state == 4 ? "입력 잠금" : "-";
        }
        if (endTurnNumber != null) endTurnNumber.text = "No. " + Mathf.Max(0, turns.TurnNumber).ToString("000");
    }

    // ── 모달 ───────────────────────────────────────────────

    public void OpenPileModal(PileKind kind)
    {
        if (kind == PileKind.None || pileModal == null || !InputAllowed) return;
        ClearSelection();
        HideTooltip();
        OpenPile = kind;
        FillPileList(kind);
        pileModal.SetActive(true);
        if (pileScroll != null) pileScroll.verticalNormalizedPosition = 1f;
        UpdateBlocker();
    }

    public void OpenDrawPile() { OpenPileModal(PileKind.Draw); }
    public void OpenDiscardPile() { OpenPileModal(PileKind.Discard); }
    public void OpenExhaustPile() { OpenPileModal(PileKind.Exhaust); }

    void FillPileList(PileKind kind)
    {
        Deck deck = database != null ? database.CurrentDeck : null;
        List<CardDefinition> cards = null;
        string title = "";
        string note = "";
        switch (kind)
        {
            case PileKind.Draw:
                title = "뽑을 카드";
                note = "뽑을 순서는 공개하지 않습니다. 이름순으로 표시합니다.";
                if (deck != null) cards = deck.drawPile;
                break;
            case PileKind.Discard:
                title = "버린 카드";
                if (deck != null) cards = deck.discardPile;
                break;
            case PileKind.Exhaust:
                title = "소멸 카드";
                note = "소멸한 카드는 이번 전투에서 다시 뽑지 않습니다.";
                if (deck != null) cards = deck.exhaustPile;
                break;
        }
        int count = cards != null ? cards.Count : 0;
        if (pileTitle != null) pileTitle.text = title + "  <size=75%>" + count + "장</size>";
        if (pileList == null) return;
        builder.Length = 0;
        if (!string.IsNullOrEmpty(note)) builder.Append("<size=80%><color=#7a5a3a>").Append(note).Append("</color></size>\n\n");
        if (count == 0) builder.Append("카드가 없습니다.");
        else
        {
            // 같은 카드는 묶어서 보여준다. 표시용 복사 목록만 정렬한다(원본 순서는 건드리지 않는다).
            List<CardDefinition> sorted = new List<CardDefinition>(cards);
            if (kind == PileKind.Draw) sorted.Sort((a, b) => string.CompareOrdinal(a.cardName, b.cardName));
            Dictionary<string, int> counts = new Dictionary<string, int>();
            List<CardDefinition> unique = new List<CardDefinition>();
            for (int i = 0; i < sorted.Count; i++)
            {
                CardDefinition card = sorted[i];
                if (card == null) continue;
                string key = card.cardId + "|" + card.cardName + "|" + card.cost;
                if (counts.ContainsKey(key)) counts[key]++;
                else { counts[key] = 1; unique.Add(card); }
            }
            for (int i = 0; i < unique.Count; i++)
            {
                CardDefinition card = unique[i];
                int n = counts[card.cardId + "|" + card.cardName + "|" + card.cost];
                builder.Append("<b>").Append(card.cost).Append("</b>  ").Append(card.cardName);
                if (n > 1) builder.Append("  <size=85%>×").Append(n).Append("</size>");
                if (!string.IsNullOrEmpty(card.description))
                    builder.Append("\n<size=78%><color=#6b4a2e>").Append(card.description).Append("</color></size>");
                builder.Append('\n');
            }
        }
        pileList.text = builder.ToString();
    }

    public void OpenSettings()
    {
        if (!InputAllowed) return;
        ClearSelection();
        HideTooltip();
        if (settingsPanel == null)
        {
            ShowNotice("설정", "설정 화면이 연결되지 않았습니다.");
            return;
        }
        settingsHomeParent = settingsPanel.transform.parent;
        settingsHomeIndex = settingsPanel.transform.GetSiblingIndex();
        if (overlayRoot != null) settingsPanel.transform.SetParent(overlayRoot, false);
        settingsPanel.transform.SetAsLastSibling();
        settingsPanel.SetActive(true);
        settingsOpen = true;
        UpdateBlocker();
    }

    void RestoreSettingsPanel()
    {
        if (!settingsOpen) return;
        settingsOpen = false;
        if (settingsPanel != null)
        {
            settingsPanel.SetActive(false);
            if (settingsHomeParent != null)
            {
                settingsPanel.transform.SetParent(settingsHomeParent, false);
                settingsPanel.transform.SetSiblingIndex(Mathf.Min(settingsHomeIndex, settingsHomeParent.childCount - 1));
            }
        }
        UpdateBlocker();
    }

    public void ShowNotice(string title, string body)
    {
        if (noticeModal == null || IsModalOpen) return;
        ClearSelection();
        HideTooltip();
        if (noticeTitle != null) noticeTitle.text = title;
        if (noticeBody != null) noticeBody.text = body;
        noticeModal.SetActive(true);
        UpdateBlocker();
    }

    // 닫기 버튼/ESC/블로커 클릭이 부른다. 가장 위 모달 하나만 닫는다.
    public void CloseTopModal()
    {
        if (settingsOpen) RestoreSettingsPanel();
        else if (noticeModal != null && noticeModal.activeSelf) noticeModal.SetActive(false);
        else if (pileModal != null && pileModal.activeSelf) { pileModal.SetActive(false); OpenPile = PileKind.None; }
        ClearSelection();
        UpdateBlocker();
    }

    public void CloseAllModals()
    {
        HideTooltip();
        RestoreSettingsPanel();
        if (noticeModal != null) noticeModal.SetActive(false);
        if (pileModal != null) pileModal.SetActive(false);
        OpenPile = PileKind.None;
        UpdateBlocker();
    }

    void UpdateBlocker()
    {
        if (modalBlocker != null) modalBlocker.SetActive(IsModalOpen);
        EnsureCanvasSorting();
        SyncHandBlock();
    }

    // 비활성 씬에서 생성된 중첩 Canvas는 첫 활성화 때 override가 초기화될 수 있다.
    // 활성화/모달/결과 표시 시 실제 Canvas에 다시 적용한다(매 프레임 탐색 없음).
    public void EnsureCanvasSorting()
    {
        if (modalCanvas != null) { modalCanvas.overrideSorting = true; modalCanvas.sortingOrder = 500; }
        if (resultCanvas != null) { resultCanvas.overrideSorting = true; resultCanvas.sortingOrder = 600; }
    }

    // BattleStageView.HudVisibilityChanged가 부른다. 직접 숨기려면 stage.SetHudVisible을 쓴다.
    void ApplyHudVisible(bool visible)
    {
        if (hudGroup == null) return;
        hudGroup.alpha = visible ? 1f : 0f;
        hudGroup.interactable = visible;
        hudGroup.blocksRaycasts = visible;
        if (!visible) { HideTooltip(); CloseAllModals(); }
        SyncHandBlock();
    }

    bool HudVisible { get { return hudGroup == null || hudGroup.blocksRaycasts; } }

    // ── 툴팁 ───────────────────────────────────────────────

    void AddHover(GameObject target, System.Func<string> text)
    {
        EventTrigger trigger = target.GetComponent<EventTrigger>();
        if (trigger == null) trigger = target.AddComponent<EventTrigger>();
        EventTrigger.Entry enter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
        enter.callback.AddListener(_ => ShowTooltip((RectTransform)target.transform, text()));
        EventTrigger.Entry exit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
        exit.callback.AddListener(_ => HideTooltip());
        trigger.triggers.Add(enter);
        trigger.triggers.Add(exit);
    }

    void ShowTooltip(RectTransform source, string text)
    {
        if (tooltip == null || tooltipText == null || string.IsNullOrEmpty(text) || IsModalOpen) return;
        tooltipText.text = text;
        tooltip.gameObject.SetActive(true);
        // 처음에는 비활성 TMP의 폰트/텍스트 캐시가 준비되지 않을 수 있다.
        tooltipText.ForceMeshUpdate(true, true);
        Vector2 size = tooltipText.GetPreferredValues(text, tooltipWidth - 24f, float.PositiveInfinity);
        tooltip.sizeDelta = new Vector2(tooltipWidth, size.y + 22f);
        tooltip.gameObject.SetActive(true);
        // 대상 아래 가운데에 놓고, 화면 밖으로 나가지 않게 부모 영역 안으로 맞춘다.
        Vector3 below = source.TransformPoint(new Vector3(source.rect.center.x, source.rect.yMin - 8f, 0f));
        RectTransform parent = (RectTransform)tooltip.parent;
        Vector3 local = parent.InverseTransformPoint(below);
        float halfW = tooltip.sizeDelta.x / 2f;
        local.x = Mathf.Clamp(local.x, parent.rect.xMin + halfW + 8f, parent.rect.xMax - halfW - 8f);
        local.y = Mathf.Max(local.y, parent.rect.yMin + tooltip.sizeDelta.y + 8f);
        tooltip.localPosition = new Vector3(local.x, local.y, 0f);
    }

    public void HideTooltip()
    {
        if (tooltip != null) tooltip.gameObject.SetActive(false);
    }

    public void ShowStatusTooltip(RectTransform source, string text)
    {
        ShowTooltip(source, text);
    }

    static void ClearSelection()
    {
        // 클릭한 버튼이 선택 상태로 남아 Space/Enter 제출로 다시 눌리지 않게 한다.
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
    }
}
