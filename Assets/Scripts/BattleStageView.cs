using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// 중앙 극장 무대 표시 담당. 전투 규칙·손패·HUD는 건드리지 않는다.
// - 무대 그림: 현재는 원본 합성 1장(stageFull, TheaterStage_Full.png = Figma 691:7426 #1)을 화면 cover로 깐다.
//   원본이 뒷배경·커튼·바닥 합성이라 분리 불가. 분리 레이어(backdrop~valance)는 별도 원본이 생길 때를 위한 빈 슬롯이며,
//   stageFull이 있으면 Sprite가 없는 분리 슬롯은 숨긴다.
// - 개체 배치: 플레이어 왼쪽, 활성 몬스터 슬롯을 중앙~오른쪽에 균등 배치(1920×1080 기준, 발 y = footY).
//   몬스터 슬롯 RectTransform(=BattleMonster, 카드 드롭 판정 영역)을 옮긴다. 표찰은 BattleActorView가 따라간다.
// - 연출 연결 지점: SetPresentationLock / SetHudVisible. 오늘은 상태 보관·이벤트·표찰 숨김만 한다.
//   실제 입력 차단은 손패/HUD 담당이 PresentationLocked 또는 이벤트를 읽어 처리한다.
public class BattleStageView : MonoBehaviour
{
    [Header("연결 (읽기 전용)")]
    public BattleContext battle;

    [Header("무대 그림 (raycast 끔)")]
    public Image stageFull;
    public Sprite stageFullSprite;
    [Tooltip("원본을 위로 올리는 양(px). 그림의 무대 바닥을 캐릭터 발 높이에 맞추고 아래 손패 영역을 비운다.")]
    public float stageArtOffsetY = 130f;
    public Vector2 coverSize = new Vector2(1920, 1080);

    [Header("분리 레이어 슬롯 (원본 분리 자산이 생기면 사용)")]
    public Image backdrop;
    public Image floor;
    public Image apron;
    public Image curtainLeft;
    public Image curtainRight;
    public Image valance;

    [Header("원본 그림 (비우면 임시 단색 유지, 넣으면 Awake에서 적용)")]
    public Sprite backdropSprite;
    public Sprite floorSprite;
    public Sprite apronSprite;
    public Sprite curtainLeftSprite;
    public Sprite curtainRightSprite;
    public Sprite valanceSprite;

    [Header("개체")]
    public BattleActorView player;
    public RectTransform playerBody;
    public List<BattleActorView> monsters = new List<BattleActorView>();
    public RectTransform plateLayer;
    public CanvasGroup plateGroup;

    [Header("배치 (1920×1080 기준, 중앙 무대 y -220~180)")]
    public float footY = -150f;
    public float playerX = -560f;
    public float enemyMinX = -150f;
    public float enemyMaxX = 690f;
    public float enemySpacingMax = 280f;

    // Scene 기반 3D 모드(CombatWorldView.SceneBased)에서는 3D Spawn이 위치 기준이므로 UI 자동 배치를 끈다.
    // 켜져 있는 동안 몬스터/플레이어 RectTransform은 WorldView가 3D 투영 위치로 옮긴다. 끄면 다음 프레임에 기존 배치로 복구.
    public bool LayoutSuppressed
    {
        get { return layoutSuppressed; }
        set { if (layoutSuppressed == value) return; layoutSuppressed = value; layoutKey = -1; }
    }
    bool layoutSuppressed;

    public bool PresentationLocked { get; private set; }
    public bool HudVisible { get; private set; } = true;
    public event System.Action<bool> PresentationLockChanged;
    public event System.Action<bool> HudVisibilityChanged;

    int layoutKey = -1;

    void Awake()
    {
        HudVisible = true;
        ApplyArt();
    }

    // 원본 배경 자산이 확보되면 Sprite만 넣고 호출(또는 Play 시작 시 자동).
    [ContextMenu("Apply Stage Art")]
    public void ApplyArt()
    {
        if (stageFull != null)
        {
            if (stageFullSprite != null) stageFull.sprite = stageFullSprite;
            Sprite full = stageFull.sprite;
            stageFull.gameObject.SetActive(full != null);
            if (full != null)
            {
                // cover: 높이·폭 중 모자란 쪽에 맞추고 비율 유지(남는 좌우/상하는 잘림).
                float aspect = full.rect.width / full.rect.height;
                float w = Mathf.Max(coverSize.x, coverSize.y * aspect);
                RectTransform r = stageFull.rectTransform;
                r.anchorMin = r.anchorMax = r.pivot = new Vector2(0.5f, 0.5f);
                r.sizeDelta = new Vector2(w, w / aspect);
                r.anchoredPosition = new Vector2(0, stageArtOffsetY);
                stageFull.color = Color.white;
                stageFull.raycastTarget = false;
            }
        }
        Apply(backdrop, backdropSprite);
        Apply(floor, floorSprite);
        Apply(apron, apronSprite);
        Apply(curtainLeft, curtainLeftSprite);
        Apply(curtainRight, curtainRightSprite);
        Apply(valance, valanceSprite);
    }

    void Apply(Image image, Sprite sprite)
    {
        if (image == null) return;
        if (sprite == null)
        {
            // 합성 원본이 있으면 임시 단색 슬롯은 숨긴다.
            if (stageFull != null && stageFull.sprite != null) image.gameObject.SetActive(false);
            return;
        }
        image.gameObject.SetActive(true);
        image.sprite = sprite;
        image.color = Color.white;
        image.raycastTarget = false;
    }

    void LateUpdate()
    {
        LayoutMonsters(false);
    }

    // 활성 슬롯 구성이 바뀌면(웨이브 교체·소환) 즉시 다시 배치한다. 드롭 판정 위치가 늦게 따라오지 않도록 보간하지 않는다.
    // 쓰러진 슬롯은 활성 상태로 남아 자리를 유지한다(전투 규칙이 HideSlot할 때만 빠진다).
    public void LayoutMonsters(bool force)
    {
        if (layoutSuppressed) return;
        int key = 0, n = 0;
        for (int i = 0; i < monsters.Count; i++)
        {
            RectTransform body = Body(monsters[i]);
            if (body != null && body.gameObject.activeSelf) { key |= 1 << i; n++; }
        }
        if (key == layoutKey && !force) return;
        layoutKey = key;
        float spacing = n > 1 ? Mathf.Min(enemySpacingMax, (enemyMaxX - enemyMinX) / (n - 1)) : 0;
        float center = (enemyMinX + enemyMaxX) * 0.5f;
        int slot = 0;
        for (int i = 0; i < monsters.Count; i++)
        {
            if ((key & (1 << i)) == 0) continue;
            Body(monsters[i]).anchoredPosition = new Vector2(center + (slot - (n - 1) * 0.5f) * spacing, footY);
            slot++;
        }
        if (playerBody != null) playerBody.anchoredPosition = new Vector2(playerX, footY);
    }

    static RectTransform Body(BattleActorView view)
    {
        return view != null && view.monster != null ? view.monster.transform as RectTransform : null;
    }

    // ── 3D·클로즈업 연결 지점 ──
    // 카메라 클로즈업 시작/끝에서 호출. 입력 잠금 자체는 구독자가 처리한다.
    public void SetPresentationLock(bool locked)
    {
        if (PresentationLocked == locked) return;
        PresentationLocked = locked;
        if (PresentationLockChanged != null) PresentationLockChanged(locked);
    }

    // HUD·개체 표찰 표시 여부를 한 곳에서. 표찰은 여기서 숨기고, HUD는 구독자가 숨긴다.
    public void SetHudVisible(bool visible)
    {
        if (HudVisible == visible) return;
        HudVisible = visible;
        if (plateGroup != null) plateGroup.alpha = visible ? 1f : 0f;
        if (HudVisibilityChanged != null) HudVisibilityChanged(visible);
    }

    // 전투 개체 ID(+생애)로 표시 개체를 찾는다. 미래 3D 모델·VFX도 같은 키를 쓴다. 플레이어는 id 0.
    public BattleActorView FindActor(int actorId, int life)
    {
        if (player != null && player.Matches(actorId, life)) return player;
        for (int i = 0; i < monsters.Count; i++)
            if (monsters[i] != null && monsters[i].Matches(actorId, life)) return monsters[i];
        return null;
    }

    public BattleActorView FindActor(CardTarget target)
    {
        if (target == null) return null;
        for (int i = 0; i < monsters.Count; i++)
            if (monsters[i] != null && monsters[i].monster == target) return monsters[i];
        return null;
    }
}
