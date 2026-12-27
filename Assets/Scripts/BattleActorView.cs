using UnityEngine;
using UnityEngine.UI;
using TMPro;

// 무대 위 전투 개체 하나(플레이어 또는 몬스터 슬롯)의 표찰 표시만 담당한다. 전투 값은 읽기만 한다.
// - 머리 위: 다음 행동 표찰(실제 BattleMonster.NextActionText) + 브레이크 게이지. 플레이어는 없음.
// - 발 아래: 이름 · 방어도 · 현재/최대 HP 게이지 · 상태 글자.
// - 발밑 링: 현재 선택 대상 강조(원화 전체를 덮지 않는다).
// 표찰은 BattleStageView.plateLayer 안에 있고 headAnchor/footAnchor 위치를 매 프레임 따라간다.
// 미래 3D: anchor를 3D 모델의 머리/발 Transform으로 바꾸고 worldCamera를 넣으면 화면 좌표로 투영해 붙는다.
public class BattleActorView : MonoBehaviour, UnityEngine.EventSystems.IPointerEnterHandler, UnityEngine.EventSystems.IPointerExitHandler
{
    [Header("전투 데이터 (읽기 전용)")]
    public BattleMonster monster;          // 비어 있으면 플레이어
    public BattleContext battle;
    public HandManager hand;               // 플레이어 직업 이름
    public CardEffectResolver effects;     // 궁수 사냥감 표시(선택)
    public BattleHudView hud;

    [Header("위치 기준")]
    public Transform headAnchor;
    public Transform footAnchor;
    public Camera worldCamera;             // 3D anchor일 때만. UI anchor면 비워 둔다.
    public RectTransform worldViewRect;    // 3D 카메라 RenderTexture를 보여주는 RawImage. 있으면 viewport→rect로 투영(기존 모드만).
    [Tooltip("Scene 기반 직접 렌더: anchor가 화면 밖으로 이만큼(viewport 비율) 넘으면 표찰을 숨긴다.")]
    public float offscreenMargin = 0.1f;
    // Scene 기반 모드에서 CombatWorldView가 설정: 3D 모델이 사망 후 숨겨졌으면 표찰·링도 숨긴다.
    [System.NonSerialized] public bool sceneActorHidden;
    public Vector2 headOffset = new Vector2(0, 52);
    public Vector2 footOffset = new Vector2(0, -34);

    [Header("머리 위 표찰")]
    public RectTransform intentPlate;
    public Image intentBack;
    public TMP_Text intentCaption;
    public TMP_Text intentName;
    public Image breakFill;
    public MonsterIntentView intentIcons;

    [Header("발 아래 표찰")]
    public RectTransform infoPlate;
    public Image infoFrame;
    public TMP_Text nameText;
    public TMP_Text blockText;
    public TMP_Text hpText;
    public Image hpFill;
    public TMP_Text statusText;
    [Header("방어 중 체력 표시")]
    public GameObject blockIndicator;
    public Sprite normalHealthSprite;
    public Sprite guardedHealthSprite;

    [Header("선택 링 (무대 RingLayer 안, 캐릭터 뒤)")]
    public Image ring;
    public Vector2 ringOffset = new Vector2(0, 6);

    [Header("색")]
    public Color attackColor = new Color(0.36f, 0.09f, 0.1f, 0.96f);
    public Color supportColor = new Color(0.3f, 0.29f, 0.12f, 0.96f);
    public Color prepareColor = new Color(0.16f, 0.22f, 0.27f, 0.96f);
    public Color idleColor = new Color(0.22f, 0.17f, 0.13f, 0.96f);
    public Color ringSelected = new Color(1f, 0.8f, 0.35f, 0.95f);
    public Color ringIdle = new Color(0f, 0f, 0f, 0.35f);
    public Color frameSelected = new Color(1f, 0.8f, 0.35f, 1f);
    public Color frameIdle = new Color(0.62f, 0.47f, 0.24f, 1f);

    // 개체 동일성: 같은 슬롯 객체라도 life가 바뀌면 다른 개체다. 3D 모델·연출도 이 쌍으로 찾는다.
    public bool IsPlayer { get { return monster == null; } }
    public int ActorId { get { return monster != null ? monster.GetInstanceID() : 0; } }
    public int Life { get { return monster != null ? monster.life : 0; } }
    public CardTarget Target { get { return monster; } }

    Canvas canvas;
    int shownLife = -1;
    float nextIntentRefresh, nextStatusRefresh;
    float shownHp = -1, shownMax = -1, shownBlock = -1, shownBreak = -1;
    string shownStatus, shownIntent, shownName;
    int selectedState = -1;
    bool platesVisible = true;
    CombatSceneTargetArea intentBlocker, infoBlocker;
    bool blockersOn;
    CanvasGroup plateGroup; // 연출 중 표찰 숨김(alpha 0)이면 블로커도 끈다
    const float IntentRefreshInterval = 0.1f;

    void Awake()
    {
        canvas = GetComponentInParent<Canvas>();
    }

    void LateUpdate()
    {
        bool visible = IsPlayer ? battle != null : monster.gameObject.activeInHierarchy;
        // Scene 기반 직접 렌더: 사망 후 모델이 숨겨졌거나 발 anchor가 카메라 뒤/화면 밖이면 표찰을 숨긴다(엉뚱한 위치에 남지 않게).
        if (visible && DirectProjection && (sceneActorHidden || !OnScreen(footAnchor))) visible = false;
        SetVisible(visible);
        if (!visible) { UpdateBlockers(false); return; }

        if (!IsPlayer && monster.life != shownLife)
        {
            // 새 개체(소환·웨이브 교체): 캐시를 비워 즉시 새로 표시한다.
            shownLife = monster.life;
            shownHp = shownMax = shownBlock = shownBreak = -1;
            shownStatus = shownIntent = shownName = null;
            selectedState = -1;
            nextIntentRefresh = nextStatusRefresh = 0;
        }

        Place(intentPlate, headAnchor, headOffset);
        Place(infoPlate, footAnchor, footOffset);
        if (ring != null) Place(ring.rectTransform, footAnchor, ringOffset);
        RefreshInfo();
        if (!IsPlayer) RefreshIntent();
        RefreshSelection();
        UpdateBlockers(true); // 표찰 위치·활성 확정 뒤
    }

    void SetVisible(bool visible)
    {
        if (visible == platesVisible) return;
        platesVisible = visible;
        if (intentPlate != null) intentPlate.gameObject.SetActive(visible && !IsPlayer);
        if (infoPlate != null) infoPlate.gameObject.SetActive(visible);
        if (ring != null) ring.gameObject.SetActive(visible);
    }

    // anchor 위치를 표찰 부모 좌표로 옮긴다. 같은 Canvas의 UI anchor면 바로, 3D anchor면 카메라 투영.
    void Place(RectTransform plate, Transform anchor, Vector2 offset)
    {
        if (plate == null || anchor == null) return;
        RectTransform parent = plate.parent as RectTransform;
        if (parent == null) return;
        Vector2 local;
        if (worldCamera != null && worldViewRect != null)
        {
            // RT 해상도와 실제 화면 해상도가 달라도 일치: WorldToViewportPoint → RawImage.rect → 표찰 부모 좌표.
            if (!CombatWorldView.WorldToRectLocal(worldCamera, worldViewRect, anchor.position, parent, out local)) return;
        }
        else if (worldCamera != null)
        {
            // Scene 기반 직접 렌더: 실제 카메라 WorldToScreenPoint → Canvas 좌표. 카메라 뒤면 갱신하지 않는다(LateUpdate에서 숨김).
            if (!CombatWorldView.WorldToCanvasLocal(worldCamera, anchor.position, parent, -1f, out local)) return;
        }
        else local = parent.InverseTransformPoint(anchor.position);
        plate.localPosition = new Vector3(local.x + offset.x, local.y + offset.y, 0);
    }

    bool DirectProjection { get { return worldCamera != null && worldViewRect == null; } }

    bool OnScreen(Transform anchor)
    {
        if (anchor == null || worldCamera == null || !worldCamera.isActiveAndEnabled) return false;
        Vector3 vp = worldCamera.WorldToViewportPoint(anchor.position);
        if (vp.z <= worldCamera.nearClipPlane) return false;
        float m = Mathf.Max(0f, offscreenMargin);
        return vp.x >= -m && vp.x <= 1f + m && vp.y >= -m && vp.y <= 1f + m;
    }

    // ── 표찰 클릭/드롭 블로커 (Scene 기반 모드 전용) ──
    // 표찰 자체 Graphic은 대부분 raycast를 받지 않아 클릭/드롭이 뒤의 몬스터 타겟 영역으로 관통한다.
    // 표찰마다 그리지 않는 블로커를 plateLayer(=표찰 부모의 부모, 몬스터 슬롯보다 위 형제) 맨 뒤에 두고 표찰 사각형을 따라가게 한다.
    // 이 객체 계층 밖에 두므로 기존 상태 툴팁(Status 텍스트 hover) 동작은 그대로다. 디자인·배치·색은 바꾸지 않는다.
    public void SetPlateBlockers(bool on)
    {
        blockersOn = on;
        if (!on)
        {
            if (intentBlocker != null) intentBlocker.SetActive(false);
            if (infoBlocker != null) infoBlocker.SetActive(false);
        }
    }

    void UpdateBlockers(bool visible)
    {
        if (!blockersOn) return;
        SyncBlocker(ref intentBlocker, intentPlate, visible && !IsPlayer, "IntentBlocker");
        SyncBlocker(ref infoBlocker, infoPlate, visible, "InfoBlocker");
    }

    void SyncBlocker(ref CombatSceneTargetArea blocker, RectTransform plate, bool visible, string label)
    {
        if (plate == null) return;
        RectTransform host = transform.parent as RectTransform; // plateLayer
        if (host == null) return;
        if (blocker == null)
        {
            GameObject go = new GameObject(name + "_" + label, typeof(RectTransform), typeof(CanvasRenderer), typeof(CombatSceneTargetArea));
            go.layer = plate.gameObject.layer;
            go.transform.SetParent(host, false);
            go.transform.SetAsFirstSibling(); // 표찰 그림 뒤(그리지 않음), 몬스터 슬롯보다는 위(plateLayer가 뒤 형제)
            blocker = go.GetComponent<CombatSceneTargetArea>();
            blocker.padding = 0f;
        }
        if (plateGroup == null) plateGroup = GetComponentInParent<CanvasGroup>();
        bool show = visible && plate.gameObject.activeInHierarchy && (plateGroup == null || plateGroup.alpha > 0.01f);
        if (!show) { blocker.SetActive(false); return; }
        blocker.MatchRect(plate);
    }

    void OnDestroy()
    {
        if (intentBlocker != null) Destroy(intentBlocker.gameObject);
        if (infoBlocker != null) Destroy(infoBlocker.gameObject);
    }

    void RefreshInfo()
    {
        float hp, max, block;
        string name;
        if (IsPlayer)
        {
            hp = battle.Health; max = battle.MaxHealth; block = battle.Block;
            name = hand != null ? FrontendController.JobDisplayName(hand.SelectedJob) : "";
            if (string.IsNullOrEmpty(name)) name = "플레이어";
        }
        else
        {
            hp = monster.health; max = monster.maxHealth; block = monster.block;
            name = monster.monsterName;
        }
        if (name != shownName && nameText != null) { shownName = name; nameText.text = name; }
        if (hp != shownHp || max != shownMax)
        {
            shownHp = hp; shownMax = max;
            if (hpText != null) hpText.text = hp > 0 || IsPlayer ? hp.ToString("0.#") + " / " + max.ToString("0.#") : "쓰러짐";
            if (hpFill != null) hpFill.fillAmount = max > 0 ? Mathf.Clamp01(hp / max) : 0;
        }
        if (block != shownBlock)
        {
            shownBlock = block;
            if (blockText != null) blockText.text = block.ToString("0.#");
            bool guarded = block > 0;
            if (blockIndicator != null) blockIndicator.SetActive(guarded);
            Sprite sprite = guarded ? guardedHealthSprite : normalHealthSprite;
            if (hpFill != null && sprite != null) hpFill.sprite = sprite;
        }

        if (statusText == null || Time.unscaledTime < nextStatusRefresh) return;
        nextStatusRefresh = Time.unscaledTime + IntentRefreshInterval;
        string status = IsPlayer ? PlayerStatusText() : StatusText();
        if (status != shownStatus)
        {
            shownStatus = status;
            statusText.text = status;
            statusText.gameObject.SetActive(status.Length > 0);
        }
    }

    string PlayerStatusText()
    {
        if (effects == null) return "";
        System.Text.StringBuilder text = new System.Text.StringBuilder();
        if (effects.stageProps.IsStealthed) Add(text, "은신", -1);
        if (effects.guaranteedCounter || effects.passives.battleCryReady) Add(text, "반격 준비", -1);
        if (effects.counterChance > 0) Add(text, "반격 " + effects.counterChance + "%", -1);
        return text.ToString();
    }

    public void OnPointerEnter(UnityEngine.EventSystems.PointerEventData data)
    {
        if (data.pointerEnter != null && data.pointerEnter.GetComponentInParent<MonsterIntentView>() != null) return;
        if (hud != null && statusText != null && statusText.gameObject.activeSelf)
            hud.ShowStatusTooltip(statusText.rectTransform, "<b>현재 상태</b>\n" + statusText.text + "\n<size=80%>숫자는 남은 행동/턴 수입니다. 방어도와 브레이크는 별도 게이지를 확인하세요.</size>");
    }

    public void OnPointerExit(UnityEngine.EventSystems.PointerEventData data)
    {
        if (hud != null) hud.HideTooltip();
    }

    // 실제 상태 값만 짧은 글자로. 판정은 하지 않는다.
    string StatusText()
    {
        System.Text.StringBuilder s = new System.Text.StringBuilder();
        if (monster.health <= 0) return "";
        Add(s, "화상", monster.burnTurns);
        Add(s, "중독", monster.poisonTurns);
        Add(s, "기절", monster.stunTurns);
        Add(s, "침묵", monster.silenceTurns);
        Add(s, "무기 파괴", monster.weaponBrokenTurns);
        Add(s, "퇴장", monster.outsideTurns);
        if (monster.trap) Add(s, "함정", -1);
        if (monster.explosiveTrap) Add(s, "폭발 함정", -1);
        if (monster.nextAttackBonus > 0) Add(s, "강화 +" + monster.nextAttackBonus.ToString("0.#"), -1);
        if (effects != null && effects.prey == monster) Add(s, "사냥감", -1);
        return s.ToString();
    }

    // turns: 남은 턴 수(0 이하면 표시 안 함). flag용은 -1을 넘겨 숫자 없이 표시.
    static void Add(System.Text.StringBuilder s, string label, int turns)
    {
        if (turns == 0) return;
        if (s.Length > 0) s.Append("  ");
        s.Append(label);
        if (turns > 0) s.Append(' ').Append(turns);
    }

    void RefreshIntent()
    {
        if (intentPlate == null) return;
        bool alive = monster.health > 0;
        if (intentPlate.gameObject.activeSelf != alive) intentPlate.gameObject.SetActive(alive);
        if (!alive) return;

        if (breakFill != null && monster.breakGauge != shownBreak)
        {
            shownBreak = monster.breakGauge;
            breakFill.fillAmount = Mathf.Clamp01(monster.breakGauge / 100f);
        }
        // 문구는 BattleMonster.NextActionText()를 그대로 쓴다. 매 프레임 문자열을 만들지 않도록 짧게 간격을 둔다.
        if (Time.unscaledTime < nextIntentRefresh) return;
        nextIntentRefresh = Time.unscaledTime + IntentRefreshInterval;
        if (intentIcons != null) { intentIcons.Refresh(); return; }
        string action = monster.outsideTurns > 0 ? "극장 밖 (" + monster.outsideTurns + ")" : monster.NextActionText();
        string caption;
        Color color;
        Classify(out caption, out color);
        string key = caption + "|" + action;
        if (key == shownIntent) return;
        shownIntent = key;
        if (intentName != null) intentName.text = action;
        if (intentCaption != null) intentCaption.text = caption;
        if (intentBack != null) intentBack.color = color;
    }

    // 행동 판정은 개체가 제공한다. 화면은 분류 문구에 맞는 색만 고른다.
    void Classify(out string caption, out Color color)
    {
        caption = monster.NextActionCaption();
        color = idleColor;
        if (caption.Contains("불가") || caption.Contains("무산")) return;
        if (caption.Contains("준비") || caption.Contains("방어")) color = prepareColor;
        else if (caption.Contains("지원") || caption.Contains("소환")) color = supportColor;
        else if (caption.Contains("공격") || caption.Contains("협공")) color = attackColor;
    }

    void RefreshSelection()
    {
        bool selected = !IsPlayer && battle != null && battle.SelectedTarget == (CardTarget)monster && monster.IsAvailable();
        int state = selected ? 1 : 0;
        if (state == selectedState) return;
        selectedState = state;
        if (ring != null) ring.color = selected ? ringSelected : ringIdle;
        if (infoFrame != null) infoFrame.color = selected ? frameSelected : frameIdle;
    }

    public bool Matches(int actorId, int life)
    {
        return ActorId == actorId && Life == life;
    }
}
