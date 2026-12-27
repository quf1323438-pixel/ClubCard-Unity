using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// 3D 전투 표시 담당. 전투 개체(플레이어/몬스터 슬롯)마다 3D 모델 하나를 동기화한다. 전투 규칙은 읽기만 한다.
// 개체 키 = BattleActorView.ActorId + life + 종류(몬스터 kind / 플레이어 직업). 하나라도 바뀌면 모델을 다시 만든다.
//
// 두 경로 (sceneRig 연결 여부로 결정, SceneBased)
//  ■ Scene 기반(sceneRig 있음, 새 구조): Scene Transform → 3D 배우 → 표찰/타겟 UI.
//    - 전투 카메라(sceneRig.battleCamera)가 화면에 직접 출력. RT 생성·RawImage 표시·Composition.Apply·환경 Build·UI→world 역산 없음.
//    - 배우 = sceneRig.playerSpawn / enemySlots[i](stage.monsters[i]와 고정 대응, 왼쪽부터 0,1,2) Transform 위치·회전·scale
//      × CombatSceneActorSlot 수동 오프셋. 사망·소환으로 슬롯을 재정렬하지 않는다.
//    - 표찰은 실제 카메라 WorldToScreenPoint → Canvas. HeadAnchor는 모델 자식(모델 scale을 따라감).
//    - BattleStageView 자동 배치 끔. 몬스터/플레이어 RectTransform은 3D 발 위치 투영점으로 옮기고,
//      카드 드롭/클릭 판정은 몬스터 자식 CombatSceneTargetArea(그리지 않는 Graphic)가 모델 bounds 투영 사각형을 덮는다.
//    - 카메라 기본 자세·FOV = sceneRig(HomePosition/HomeRotation/HomeFov). ResetCamera = RestoreCameraHome.
//  ■ 기존(sceneRig 없음): 카메라→RenderTexture→RawImage, UI 슬롯 화면 위치에서 모델 위치 역산. 백업 씬 호환용으로 그대로 유지.
public class CombatWorldView : MonoBehaviour
{
    [Header("연결")]
    public BattleStageView stage;
    public HandManager hand;
    public Camera worldCamera;
    [Tooltip("Scene 기반 무대 리그. 연결하면 새 구조(직접 렌더·Scene Spawn 배치), 비우면 기존 RenderTexture 구조.")]
    public CombatSceneRig sceneRig;
    public RawImage worldImage;          // StageRoot 안, 표찰·HUD 아래, raycast 끔
    public Transform worldRoot;          // 모델 부모(카메라 리그). Main Camera 시야 밖에 둔다.
    [Tooltip("3D 무대 환경(선택). 비우면 기존처럼 투명 배경 + 2D 배경 합성.")]
    public CombatStageEnvironment environment;
    [Tooltip("기본 구도 시험값(선택). 비우거나 끄면 기존 구도.")]
    public CombatComposition composition;
    public PlayerArtView playerArt;      // 숨김(alpha 0)만. 삭제하지 않는다.
    public List<MonsterArtView> monsterArts = new List<MonsterArtView>();

    [Header("프리팹 (Generated/Players, Generated/Monsters)")]
    public GameObject warriorPrefab;
    public GameObject magePrefab;
    public GameObject archerPrefab;
    public GameObject pairHandPrefab;
    public GameObject signHolderPrefab;
    public GameObject clownPrefab;
    public GameObject practicePrefab;    // 비우면 연습 몬스터는 2D 원화 유지

    [Header("RenderTexture")]
    public Vector2Int renderSize = new Vector2Int(1920, 1080);

    [Header("기준 카메라 자세 (worldRoot 기준) [테스트값]")]
    public Vector3 basePosition = new Vector3(0, 1.6f, -10f);
    public Vector3 baseEuler = new Vector3(4f, 0, 0);
    public float baseFov = 30f;

    [Header("배치 [테스트값]")]
    public float groundY = 0f;
    public float playerYaw = 20f;        // 프리팹 +X 정면 가정, 약간 카메라 쪽으로
    // 몬스터 원본 정면 = +Z (PM 4방향 12캡처 확정: Yaw0 뒤 / 180 앞 / 90 오른쪽 / 270 왼쪽).
    // yaw θ면 +Z → (sinθ, 0, cosθ). 230 = (−0.77, 0, −0.64): 플레이어(−X) 쪽 + 카메라(−Z) 쪽.
    // PM 시험: 230에서 눈/팻말/얼굴이 앞 + 플레이어 쪽(왼쪽)으로 보임. 이전 70은 등이 보였음.
    public float pairHandYaw = 230f;
    public float signHolderYaw = 230f;
    public float clownYaw = 230f;
    public float monsterYaw = 230f;      // 연습 몬스터 등 기타
    [Tooltip("1 유지 권장. 크기는 최종 Generated prefab(높이 약 2m)을 따른다. 런타임 재정규화 없음.")]
    public float modelScale = 1f;
    [Tooltip("표찰 HeadAnchor 높이(m). 계약 2m. Scene 기반 모드에서는 '월드 높이(m)'로 쓴다: 모델 scale과 무관하게 발에서 이 높이에 고정.")]
    public float headAnchorHeight = 2f;
    public float deathHideDelay = 0.6f;
    public Color outsideTint = new Color(0.45f, 0.45f, 0.5f, 1f);

    [Header("Scene 기반: 3D를 가리는 기존 2D 배경")]
    [Tooltip("Scene 기반 모드에서만 숨기고 모드 종료 시 원래대로 복구한다(GameObject 활성은 건드리지 않음). raycast를 받는 Graphic은 enabled를 유지한 채 alpha 0(빈 무대 드롭 면 보존), 나머지는 enabled=false.\n" +
        "BattleView/Background와 BattleStageView의 stageFull·분리 레이어만 넣는다. HUD·손패·커튼 전환 overlay는 넣지 않는다.")]
    public Graphic[] sceneObscuringGraphics = new Graphic[0];

    [Header("Scene 기반 타겟 영역")]
    [Tooltip("모델 bounds 투영 사각형 여유(px, Canvas 로컬).")]
    public float targetPadding = 8f;

    class Binding
    {
        public BattleActorView view;
        public CombatActor3D actor;
        public Transform uiHead, uiFoot;  // 원래 UI anchor(복구·위치 역산용)
        public Graphic art;
        public float deadSince = -1;
        public bool deathHoldAllowed;  // 처치한 그 클로즈업 안에서 죽었을 때만 클로즈업이 끝날 때까지 보여준다
        public bool deathHidden;       // 한 번 숨긴 사망 개체는 이 life가 끝날 때까지 다시 보이지 않는다
        // Scene 기반 전용
        public int slotIndex = -1;           // 몬스터 슬롯 번호(stage.monsters 순번), 플레이어 -1
        public CombatSceneTargetArea area;   // 투명 타겟 영역(몬스터 자식)
        public Graphic rootGraphic;          // 기존 슬롯 드롭 판정 Graphic(BattleMonster 루트)
        public bool rootRaycast;             // 원래 raycastTarget 값(복구용)
        public bool ringSaved, ringWasEnabled; // 2D 발밑 링 원래 enabled(Scene 모드에서만 끄고 복구)
    }

    readonly List<Binding> bindings = new List<Binding>();
    RenderTexture rt;
    bool bound;
    bool sceneActive; // Scene 경로로 켜졌는지(OnDisable 대칭 정리용)
    bool[] obscuringWasEnabled, obscuringCull, obscuringKeepRaycast;
    float[] obscuringAlpha;

    public bool SceneBased { get { return sceneRig != null; } }
    public float BaseFov { get { return SceneBased ? sceneRig.HomeFov : baseFov; } }
    public Camera Camera { get { return SceneBased && sceneRig.battleCamera != null ? sceneRig.battleCamera : worldCamera; } }
    // Scene 기반에서는 RawImage를 쓰지 않으므로 null.
    public RectTransform ViewRect { get { return !SceneBased && worldImage != null ? worldImage.rectTransform : null; } }
    public Vector3 BaseWorldPosition
    {
        get
        {
            if (SceneBased) return sceneRig.HomePosition;
            return worldRoot != null ? worldRoot.TransformPoint(basePosition) : basePosition;
        }
    }
    public Quaternion BaseWorldRotation
    {
        get
        {
            if (SceneBased) return sceneRig.HomeRotation;
            return (worldRoot != null ? worldRoot.rotation : Quaternion.identity) * Quaternion.Euler(baseEuler);
        }
    }
    // Director가 클로즈업 중이면 시체 숨김을 미룬다.
    public System.Func<bool> HoldDeathHide;

    void OnEnable()
    {
        if (SceneBased) { EnableScene(); return; }
        if (worldCamera == null || worldImage == null || stage == null) return;
        if (rt == null)
        {
            rt = new RenderTexture(Mathf.Max(16, renderSize.x), Mathf.Max(16, renderSize.y), 24, RenderTextureFormat.ARGB32);
            rt.name = "Combat3D_RT";
            rt.antiAliasing = 4;
        }
        worldCamera.targetTexture = rt;
        worldCamera.enabled = true;
        worldCamera.clearFlags = CameraClearFlags.SolidColor;
        worldCamera.backgroundColor = new Color(0, 0, 0, 0);
        worldImage.texture = rt;
        worldImage.raycastTarget = false;
        worldImage.gameObject.SetActive(true);
        if (Composing) composition.Apply(this, environment); // 기준 자세를 Bind/환경 배치보다 먼저 확정
        Bind();
        // 환경은 슬롯 접지 범위를 보고 배치하므로 Bind 뒤에 만든다. 이미 만들어졌으면 재사용(중복 생성 없음).
        if (environment != null)
        {
            environment.world = this;
            if (environment.Build()) environment.SetVisible(true);
        }
        ResetCamera();
    }

    void OnDisable()
    {
        if (sceneActive) { DisableScene(); return; }
        Unbind();
        if (environment != null) environment.SetVisible(false);
        // 리그는 씬 루트에 있으므로 전투 화면이 꺼지면 카메라도 끈다(화면에 직접 그리지 않게).
        if (worldCamera != null) { worldCamera.enabled = false; worldCamera.targetTexture = null; }
        if (worldImage != null) { worldImage.texture = null; worldImage.gameObject.SetActive(false); }
        if (rt != null) { rt.Release(); Destroy(rt); rt = null; }
    }

    // ── Scene 기반 경로 ──
    void EnableScene()
    {
        if (stage == null || sceneRig.battleCamera == null) return;
        // 기존 경로 잔여물 정리: RawImage off, 별도 legacy 카메라 off, RT 해제. 환경 Build/Composition.Apply는 하지 않는다.
        if (worldImage != null) { worldImage.texture = null; worldImage.gameObject.SetActive(false); }
        if (worldCamera != null && worldCamera != sceneRig.battleCamera) { worldCamera.enabled = false; worldCamera.targetTexture = null; }
        if (rt != null) { rt.Release(); Destroy(rt); rt = null; }
        sceneRig.SetBattleActive(true);
        HideObscuringGraphics();
        HideSlotPreviews();
        stage.LayoutSuppressed = true;
        sceneActive = true;
        Bind();
        ResetCamera();
    }

    void DisableScene()
    {
        sceneActive = false;
        Unbind();
        if (stage != null) stage.LayoutSuppressed = false; // 다음 LateUpdate에 기존 UI 배치 복구
        if (sceneRig != null) sceneRig.SetBattleActive(false);
        RestoreObscuringGraphics();
    }

    // 기존 2D 무대 배경(불투명)이 직접 렌더 3D를 덮지 않게 숨긴다. 원래 enabled/alpha/cullTransparentMesh를 기억해 종료 시 복구.
    // - raycastTarget이 켜진 Graphic(예: BattleView/Background = 빈 무대 CardDrop 드롭 면): enabled 유지, CanvasRenderer alpha 0,
    //   cullTransparentMesh=false(켜져 있으면 alpha 0에서 cull되어 GraphicRaycaster가 제외하므로) → 보이지 않지만 드롭은 계속 받는다.
    // - raycast가 없는 Graphic(stageFull 등): enabled=false.
    void HideObscuringGraphics()
    {
        if (sceneObscuringGraphics == null) return;
        int n = sceneObscuringGraphics.Length;
        if (obscuringWasEnabled == null || obscuringWasEnabled.Length != n)
        {
            obscuringWasEnabled = new bool[n];
            obscuringAlpha = new float[n];
            obscuringCull = new bool[n];
            obscuringKeepRaycast = new bool[n];
            for (int i = 0; i < n; i++)
            {
                Graphic g = sceneObscuringGraphics[i];
                if (g == null) continue;
                obscuringWasEnabled[i] = g.enabled;
                obscuringAlpha[i] = g.canvasRenderer.GetAlpha();
                obscuringCull[i] = g.canvasRenderer.cullTransparentMesh;
                obscuringKeepRaycast[i] = g.raycastTarget;
            }
        }
        EnforceObscuringHidden();
    }

    // BattleStageView.ApplyArt 등이 다시 켜거나 alpha를 바꿔도 숨김이 유지되도록 매 프레임 확인(값 비교만, 비용 작음).
    void EnforceObscuringHidden()
    {
        if (sceneObscuringGraphics == null || obscuringKeepRaycast == null) return;
        for (int i = 0; i < sceneObscuringGraphics.Length && i < obscuringKeepRaycast.Length; i++)
        {
            Graphic g = sceneObscuringGraphics[i];
            if (g == null) continue;
            if (obscuringKeepRaycast[i])
            {
                CanvasRenderer cr = g.canvasRenderer;
                if (cr.cullTransparentMesh) cr.cullTransparentMesh = false;
                if (cr.GetAlpha() != 0f) cr.SetAlpha(0f);
            }
            else if (g.enabled) g.enabled = false;
        }
    }

    void RestoreObscuringGraphics()
    {
        if (sceneObscuringGraphics == null || obscuringWasEnabled == null) return;
        for (int i = 0; i < sceneObscuringGraphics.Length && i < obscuringWasEnabled.Length; i++)
        {
            Graphic g = sceneObscuringGraphics[i];
            if (g == null) continue;
            g.canvasRenderer.cullTransparentMesh = obscuringCull[i];
            g.canvasRenderer.SetAlpha(obscuringAlpha[i]);
            g.enabled = obscuringWasEnabled[i];
        }
        obscuringWasEnabled = null;
        obscuringAlpha = null;
        obscuringCull = null;
        obscuringKeepRaycast = null;
    }

    void HideSlotPreviews()
    {
        Transform spawn = sceneRig.GetSpawn(true, 0);
        HidePreview(spawn);
        if (sceneRig.enemySlots != null)
            for (int i = 0; i < sceneRig.enemySlots.Length; i++) HidePreview(sceneRig.enemySlots[i]);
    }

    static void HidePreview(Transform spawn)
    {
        CombatSceneActorSlot slot = spawn != null ? spawn.GetComponent<CombatSceneActorSlot>() : null;
        if (slot != null) slot.HidePreview();
    }

    public void ResetCamera()
    {
        if (SceneBased) { sceneRig.RestoreCameraHome(); return; }
        if (worldCamera == null) return;
        worldCamera.transform.SetPositionAndRotation(BaseWorldPosition, BaseWorldRotation);
        worldCamera.fieldOfView = baseFov;
    }

    // Scene 기반에서는 Composition을 적용하지 않는다(카메라·무대는 Scene에 저장된 값이 기준).
    bool Composing { get { return !SceneBased && composition != null && composition.Active; } }

    void Bind()
    {
        bindings.Clear();
        if (stage.player != null) bindings.Add(NewBinding(stage.player, -1));
        for (int i = 0; i < stage.monsters.Count; i++)
            if (stage.monsters[i] != null) bindings.Add(NewBinding(stage.monsters[i], i));
        if (sceneActive)
        {
            for (int i = 0; i < bindings.Count; i++)
            {
                Binding sb = bindings[i];
                sb.view.SetPlateBlockers(true);
                // 기존 모드에서는 RawImage 아래라 보이지 않던 2D 발밑 링이 직접 렌더 3D 위에 노출되므로 Scene 모드에서만 끈다(색·위치·크기 무변경).
                if (sb.view.ring != null) { sb.ringSaved = true; sb.ringWasEnabled = sb.view.ring.enabled; sb.view.ring.enabled = false; }
            }
            if (sceneRig.enemySlots == null || stage.monsters.Count > sceneRig.enemySlots.Length)
                Debug.LogWarning("[Combat3D] 몬스터 슬롯 " + stage.monsters.Count + "개 > Scene EnemySlot " +
                    (sceneRig.enemySlots != null ? sceneRig.enemySlots.Length : 0) + "개. 초과 슬롯은 3D 모델 없이 2D로 남는다.");
        }
        bound = true;
    }

    Binding NewBinding(BattleActorView view, int slotIndex)
    {
        Binding b = new Binding { view = view, uiHead = view.headAnchor, uiFoot = view.footAnchor, slotIndex = slotIndex };
        if (!view.IsPlayer)
        {
            b.rootGraphic = view.monster.GetComponent<Graphic>();
            b.rootRaycast = b.rootGraphic != null && b.rootGraphic.raycastTarget;
        }
        if (view.IsPlayer) b.art = playerArt != null ? playerArt.image : null;
        else
            for (int i = 0; i < monsterArts.Count; i++)
                if (monsterArts[i] != null && monsterArts[i].monster == view.monster) b.art = monsterArts[i].image;
        return b;
    }

    void Unbind()
    {
        for (int i = 0; i < bindings.Count; i++)
        {
            Binding b = bindings[i];
            ClearModel(b);
            if (b.view != null) b.view.SetPlateBlockers(false);
            if (b.area != null) Destroy(b.area.gameObject);
            b.area = null;
            if (b.rootGraphic != null) b.rootGraphic.raycastTarget = b.rootRaycast; // 기존 슬롯 판정 원복
            if (b.ringSaved && b.view != null && b.view.ring != null) b.view.ring.enabled = b.ringWasEnabled; // 2D 링 원복
            b.ringSaved = false;
        }
        bindings.Clear();
        bound = false;
    }

    void LateUpdate()
    {
        if (!bound) return;
        if (sceneActive)
        {
            EnforceObscuringHidden();
            for (int i = 0; i < bindings.Count; i++) SyncScene(bindings[i]);
            return;
        }
        // 스테이지 배치(LateUpdate)가 먼저 돌았어도 늦었어도, 같은 프레임에 슬롯 위치를 읽는다. 1프레임 차이는 허용.
        for (int i = 0; i < bindings.Count; i++) Sync(bindings[i]);
    }

    // Scene 기반: Spawn Transform이 기준. UI 위치가 모델을 옮기지 않는다(반대로 모델 위치가 UI를 옮긴다).
    void SyncScene(Binding b)
    {
        BattleActorView view = b.view;
        if (view == null) return;
        bool slotActive = view.IsPlayer ? stage.battle != null : view.monster.gameObject.activeInHierarchy;
        int kind = view.IsPlayer ? (hand != null ? (int)hand.SelectedJob : 0) : (int)view.monster.kind;
        Transform spawn = sceneRig.GetSpawn(view.IsPlayer, b.slotIndex);
        if (!slotActive || spawn == null) { ClearModel(b); UpdateTarget(b); return; }

        if (b.actor == null || b.actor.Life != view.Life || b.actor.Kind != kind || b.actor.ActorId != view.ActorId)
        {
            ClearModel(b);
            GameObject prefab = view.IsPlayer ? PlayerPrefab((CharacterClass)kind) : MonsterPrefab((MonsterKind)kind);
            if (prefab != null) Spawn(b, prefab, kind);
        }

        Vector3 pos; Quaternion rot; float scale;
        CombatSceneActorSlot.WorldPose(spawn, out pos, out rot, out scale);
        if (b.actor != null)
        {
            // Play 중 Spawn/오프셋을 바꿔도 즉시 따라간다(연출 Offset은 CombatActor3D가 더함).
            b.actor.Home = pos;
            b.actor.transform.rotation = rot;
            b.actor.transform.localScale = Vector3.one * LocalScaleFor(b.actor.transform.parent, scale);
            KeepHeadWorldHeight(b.actor);
            UpdateDeath(b);
            view.sceneActorHidden = !b.actor.gameObject.activeSelf;
        }
        if (b.ringSaved && view.ring != null && view.ring.enabled) view.ring.enabled = false; // 외부에서 다시 켜도 Scene 모드 동안 유지
        MoveUiBody(view, pos);
        UpdateTarget(b);
    }

    // Play 중 Spawn scale이 바뀌어도 HeadAnchor 월드 높이를 headAnchorHeight로 유지(x,z 보존).
    void KeepHeadWorldHeight(CombatActor3D actor)
    {
        Transform head = actor.HeadAnchor;
        if (head == null) return;
        float y = headAnchorHeight / Mathf.Max(1e-4f, Mathf.Abs(actor.transform.lossyScale.y));
        Vector3 lp = head.localPosition;
        if (Mathf.Abs(lp.y - y) > 1e-5f) head.localPosition = new Vector3(lp.x, y, lp.z);
    }

    static float LocalScaleFor(Transform parent, float worldScale)
    {
        float p = parent != null ? Mathf.Abs(parent.lossyScale.y) : 1f;
        return p > 1e-5f ? worldScale / p : worldScale;
    }

    // 몬스터/플레이어 UI RectTransform(BattleMonster·PlayerArt)을 3D 발 위치 투영점으로 옮긴다.
    // 모델이 없는 슬롯(2D 원화 대체)도 Spawn 위치에 놓이고, 데미지 숫자 등 UI 위치 의존 코드가 3D를 따라간다.
    void MoveUiBody(BattleActorView view, Vector3 footWorld)
    {
        RectTransform body = view.IsPlayer ? stage.playerBody : view.monster.transform as RectTransform;
        RectTransform parent = body != null ? body.parent as RectTransform : null;
        Vector2 local;
        if (parent == null || !WorldToCanvasLocal(Camera, footWorld, parent, -1f, out local)) return;
        // 발 anchor가 body 피벗과 다를 수 있으므로 원래 UI FootAnchor 오프셋만큼 보정해 FootAnchor가 투영점에 오게 한다.
        Vector3 lp = body.localPosition;
        Transform uiFoot = FindUiFoot(view);
        Vector2 footOffset = Vector2.zero;
        if (uiFoot != null && uiFoot.IsChildOf(body))
        {
            Vector3 f = parent.InverseTransformPoint(uiFoot.position);
            footOffset = new Vector2(f.x - lp.x, f.y - lp.y);
        }
        body.localPosition = new Vector3(local.x - footOffset.x, local.y - footOffset.y, lp.z);
    }

    Transform FindUiFoot(BattleActorView view)
    {
        for (int i = 0; i < bindings.Count; i++)
            if (bindings[i].view == view) return bindings[i].uiFoot;
        return null;
    }

    // 카드 드롭/클릭 판정: 살아 있는 현재 life 모델의 bounds 투영 사각형. 사망·life 불일치·카메라 뒤/화면 밖이면 끈다.
    // 모델이 없으면(2D 대체) 기존 슬롯 Graphic 판정을 쓴다. 두 판정이 동시에 켜지지 않는다.
    void UpdateTarget(Binding b)
    {
        if (b.view == null || b.view.IsPlayer) return;
        BattleMonster m = b.view.monster;
        CombatActor3D live = Live(b);
        bool slotActive = m.gameObject.activeInHierarchy;
        if (live == null)
        {
            if (b.area != null) b.area.SetActive(false);
            if (b.rootGraphic != null && b.rootGraphic.raycastTarget != b.rootRaycast) b.rootGraphic.raycastTarget = b.rootRaycast;
            return;
        }
        if (b.rootGraphic != null && b.rootGraphic.raycastTarget) b.rootGraphic.raycastTarget = false;
        if (b.area == null)
        {
            GameObject go = new GameObject("SceneTargetArea", typeof(RectTransform), typeof(CanvasRenderer), typeof(CombatSceneTargetArea));
            go.layer = m.gameObject.layer;
            go.transform.SetParent(m.transform, false);
            b.area = go.GetComponent<CombatSceneTargetArea>();
        }
        b.area.padding = targetPadding;
        bool ok = slotActive && m.health > 0 && live.gameObject.activeInHierarchy && b.area.Fit(Camera, live.WorldBounds());
        if (!ok) b.area.SetActive(false);
    }

    void UpdateDeath(Binding b)
    {
        BattleActorView view = b.view;
        // 사망: 짧게 남긴 뒤 숨김(전투 규칙상 슬롯은 남아 있다). 클로즈업 중에는 미룬다.
        bool dead = !view.IsPlayer && view.monster.health <= 0;
        if (dead)
        {
            bool hold = HoldDeathHide != null && HoldDeathHide();
            if (b.deadSince < 0) { b.deadSince = Time.unscaledTime; b.deathHoldAllowed = hold; }
            // 버그 수정(2026-12-14): 이전에는 '어떤 클로즈업이든' 진행 중이면 이미 숨긴 시체를 다시 켰다(다음 공격 때 잔상).
            // 이제는 처치한 클로즈업이 끝날 때까지만 유지하고, 한 번 숨기면 다음 웨이브/전투(새 life)까지 숨긴 채로 둔다.
            bool show = !b.deathHidden && ((b.deathHoldAllowed && hold) || Time.unscaledTime - b.deadSince < deathHideDelay);
            if (!show) b.deathHidden = true;
            if (b.actor.gameObject.activeSelf != show) b.actor.gameObject.SetActive(show);
        }
        else
        {
            b.deadSince = -1;
        b.deathHidden = b.deathHoldAllowed = false;
            b.deathHidden = b.deathHoldAllowed = false;
            if (!b.actor.gameObject.activeSelf) b.actor.gameObject.SetActive(true);
        }
    }

    void Sync(Binding b)
    {
        BattleActorView view = b.view;
        if (view == null) return;
        bool slotActive = view.IsPlayer ? stage.battle != null : view.monster.gameObject.activeInHierarchy;
        int kind = view.IsPlayer ? (hand != null ? (int)hand.SelectedJob : 0) : (int)view.monster.kind;

        if (!slotActive) { ClearModel(b); return; }
        if (b.actor == null || b.actor.Life != view.Life || b.actor.Kind != kind || b.actor.ActorId != view.ActorId)
        {
            ClearModel(b);
            GameObject prefab = view.IsPlayer ? PlayerPrefab((CharacterClass)kind) : MonsterPrefab((MonsterKind)kind);
            if (prefab == null) return; // 모델 없음: 2D 원화 유지
            Spawn(b, prefab, kind);
        }

        Vector3 home;
        if (b.uiFoot != null && SlotToHome(b.uiFoot.position, out home)) b.actor.Home = home;
        UpdateDeath(b);
    }

    void Spawn(Binding b, GameObject prefab, int kind)
    {
        if (sceneActive) { SpawnScene(b, prefab, kind); return; }
        GameObject go = Instantiate(prefab, worldRoot);
        go.name = (b.view.IsPlayer ? "P3D_" : "M3D_") + prefab.name + "_" + b.view.Life;
        float kindScale = Composing ? Mathf.Max(0.1f, composition.ScaleFor(b.view.IsPlayer, kind)) : 1f;
        go.transform.localScale = Vector3.one * modelScale * kindScale;
        if (environment != null && environment.IsBuilt) CombatStageEnvironment.SetLayerRecursive(go, environment.stageLayer);
        go.transform.rotation = (worldRoot != null ? worldRoot.rotation : Quaternion.identity) * Quaternion.Euler(0, b.view.IsPlayer ? playerYaw : MonsterYaw((MonsterKind)kind), 0);
        CombatActor3D actor = go.GetComponent<CombatActor3D>();
        if (actor == null) actor = go.AddComponent<CombatActor3D>();
        actor.Home = worldRoot != null ? worldRoot.position : Vector3.zero;
        // 앵커는 모델 자식이라 localScale이 곱해진다. kindScale은 나눠서 표찰 높이(월드)를 기존과 같게 유지.
        actor.Init(b.view.ActorId, b.view.Life, kind, headAnchorHeight * modelScale / kindScale);
        b.actor = actor;
        b.deadSince = -1;
        b.deathHidden = b.deathHoldAllowed = false;
        if (b.uiFoot != null) { Vector3 home; if (SlotToHome(b.uiFoot.position, out home)) actor.Home = home; }
        go.transform.position = actor.Home;

        // 표찰 anchor를 3D로. 투영은 RawImage rect 경유(BattleActorView.worldViewRect).
        b.view.headAnchor = actor.HeadAnchor;
        b.view.footAnchor = actor.FootAnchor;
        b.view.worldCamera = worldCamera;
        b.view.worldViewRect = ViewRect;
        if (b.art != null) b.art.canvasRenderer.SetAlpha(0f);
    }

    // Scene 기반 생성: actorsRoot 아래, Spawn 자세(위치·회전·scale × 수동 오프셋). 종류별 yaw/scale을 다시 곱하지 않는다.
    void SpawnScene(Binding b, GameObject prefab, int kind)
    {
        Transform spawn = sceneRig.GetSpawn(b.view.IsPlayer, b.slotIndex);
        if (spawn == null) return;
        Transform parent = sceneRig.actorsRoot != null ? sceneRig.actorsRoot : spawn.parent;
        Vector3 pos; Quaternion rot; float scale;
        CombatSceneActorSlot.WorldPose(spawn, out pos, out rot, out scale);
        GameObject go = Instantiate(prefab, parent);
        go.name = (b.view.IsPlayer ? "P3D_" : "M3D_") + prefab.name + "_" + b.view.Life;
        go.transform.SetPositionAndRotation(pos, rot);
        go.transform.localScale = Vector3.one * LocalScaleFor(parent, scale);
        CombatStageEnvironment.SetLayerRecursive(go, sceneRig.stageLayer);
        CombatActor3D actor = go.GetComponent<CombatActor3D>();
        if (actor == null) actor = go.AddComponent<CombatActor3D>();
        actor.Home = pos;
        // HeadAnchor는 월드 높이 headAnchorHeight(계약 2m)로 고정 → 기존 행동 표찰 높이 보존. 모델 자식이므로 실제 scale로 나눈다.
        actor.Init(b.view.ActorId, b.view.Life, kind, headAnchorHeight / Mathf.Max(1e-4f, Mathf.Abs(go.transform.lossyScale.y)));
        b.actor = actor;
        b.deadSince = -1;
        b.deathHidden = b.deathHoldAllowed = false;

        b.view.headAnchor = actor.HeadAnchor;
        b.view.footAnchor = actor.FootAnchor;
        b.view.worldCamera = Camera;
        b.view.worldViewRect = null; // 직접 렌더: WorldToScreenPoint 경로
        b.view.sceneActorHidden = false;
        if (b.art != null) b.art.canvasRenderer.SetAlpha(0f);
    }

    void ClearModel(Binding b)
    {
        if (b.view != null)
        {
            b.view.sceneActorHidden = false;
            b.view.headAnchor = b.uiHead;
            b.view.footAnchor = b.uiFoot;
            b.view.worldCamera = null;
            b.view.worldViewRect = null;
        }
        if (b.art != null) b.art.canvasRenderer.SetAlpha(1f);
        if (b.actor != null) Destroy(b.actor.gameObject);
        b.actor = null;
        b.deadSince = -1;
        b.deathHidden = b.deathHoldAllowed = false;
    }

    float MonsterYaw(MonsterKind kind)
    {
        switch (kind)
        {
            case MonsterKind.PairHand: return pairHandYaw;
            case MonsterKind.SignHolder: return signHolderYaw;
            case MonsterKind.Clown: return clownYaw;
        }
        return monsterYaw;
    }

    // 슬롯(UI 발 anchor)이 기준 카메라로 투영된 바닥점들의 worldRoot 로컬 범위. 환경 배치용. 투영 가능한 슬롯이 없으면 false.
    // 모델이 아직 없어도(Bind 직후) 원래 UI anchor를 쓰므로 안전하다.
    public bool TryGetSlotGroundBounds(out Bounds localBounds)
    {
        localBounds = new Bounds();
        bool any = false;
        if (SceneBased)
        {
            // Scene 기반: UI 역산 없이 저장된 Spawn 위치(worldRoot 로컬).
            for (int i = -1; i < (sceneRig.enemySlots != null ? sceneRig.enemySlots.Length : 0); i++)
            {
                Transform t = sceneRig.GetSpawn(i < 0, i);
                if (t == null) continue;
                Vector3 l = worldRoot != null ? worldRoot.InverseTransformPoint(t.position) : t.position;
                if (!any) { localBounds = new Bounds(l, Vector3.zero); any = true; }
                else localBounds.Encapsulate(l);
            }
            return any;
        }
        for (int i = 0; i < bindings.Count; i++)
        {
            Transform foot = bindings[i].uiFoot;
            Vector3 g;
            if (foot == null || !SlotToHome(foot.position, out g)) continue;
            Vector3 l = worldRoot != null ? worldRoot.InverseTransformPoint(g) : g;
            if (!any) { localBounds = new Bounds(l, Vector3.zero); any = true; }
            else localBounds.Encapsulate(l);
        }
        return any;
    }

    // ── 클로즈업 프레이밍: 기준 회전(+추가 pitch)·지정 FOV에서 bounds 8모서리가 viewport 안전 범위에 들도록 위치를 푼다 ──
    // 각 모서리 p(카메라 기저 좌표 P), 카메라 C에 대해 viewport x = 0.5 + (P.x-C.x)/(2·(P.z-C.z)·tanX).
    // xmin ≤ x ≤ xmax 는 C에 대해 선형 → C.z 상한과 C.x 구간이 닫힌 해로 나온다(y도 같음). 가장 가까운(C.z 최대) 해를 고르고
    // 구간 가운데에 놓아 여유를 양쪽에 같게 한다. RT 종횡비(renderSize)를 쓰므로 RawImage(=viewport 비율)와 일치.
    public bool FitBounds(Bounds bounds, Quaternion rotation, float fov, Rect safe, float minDistance, out Vector3 position)
    {
        position = BaseWorldPosition;
        // Scene 기반: 실제 카메라 출력 화면 비율. 기존: RT 비율(=RawImage).
        Camera cam = Camera;
        float aspect = SceneBased ? (cam != null ? cam.aspect : 16f / 9f)
            : renderSize.y > 0 ? (float)renderSize.x / renderSize.y : (worldCamera != null ? worldCamera.aspect : 16f / 9f);
        float tanY = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
        float tanX = tanY * aspect;
        float axMin = (safe.xMin - 0.5f) * 2f * tanX, axMax = (safe.xMax - 0.5f) * 2f * tanX;
        float ayMin = (safe.yMin - 0.5f) * 2f * tanY, ayMax = (safe.yMax - 0.5f) * 2f * tanY;
        if (axMax <= axMin || ayMax <= ayMin) return false;
        Quaternion inv = Quaternion.Inverse(rotation);
        float loX = float.MinValue, hiX = float.MaxValue, loY = float.MinValue, hiY = float.MaxValue, minZ = float.MaxValue;
        // loX = max(P.x - axMax·P.z), hiX = min(P.x - axMin·P.z) (C.z 항은 아래에서 더한다)
        Vector3 c = bounds.center, e = bounds.extents;
        for (int i = 0; i < 8; i++)
        {
            Vector3 w = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
            Vector3 P = inv * w;
            loX = Mathf.Max(loX, P.x - axMax * P.z); hiX = Mathf.Min(hiX, P.x - axMin * P.z);
            loY = Mathf.Max(loY, P.y - ayMax * P.z); hiY = Mathf.Min(hiY, P.y - ayMin * P.z);
            minZ = Mathf.Min(minZ, P.z);
        }
        // C.x ∈ [loX + axMax·Cz - ... ] 정리: P.x - Cx ≤ axMax(P.z - Cz) ⇔ Cx ≥ P.x - axMax·P.z + axMax·Cz
        //                                    P.x - Cx ≥ axMin(P.z - Cz) ⇔ Cx ≤ P.x - axMin·P.z + axMin·Cz
        // 가능 조건: loX + axMax·Cz ≤ hiX + axMin·Cz ⇔ Cz ≤ (hiX - loX)/(axMax - axMin)
        float czX = (hiX - loX) / (axMax - axMin);
        float czY = (hiY - loY) / (ayMax - ayMin);
        float cz = Mathf.Min(czX, czY, minZ - minDistance);
        float cx = ((loX + axMax * cz) + (hiX + axMin * cz)) * 0.5f;
        float cy = ((loY + ayMax * cz) + (hiY + ayMin * cz)) * 0.5f;
        position = rotation * new Vector3(cx, cy, cz);
        // 구도 override: 카메라가 무대 바닥 아래로 내려가 앞면이 발을 가리지 않게 높이 하한(정면 회전은 그대로).
        if (Composing)
        {
            float minY = (worldRoot != null ? worldRoot.position.y : 0f) + composition.closeupMinCameraY;
            if (position.y < minY) position.y = minY;
        }
        return true;
    }

    // 검증용: 현재 카메라로 bounds 8모서리 viewport 범위(xmin,ymin,xmax,ymax).
    public Rect ViewportExtent(Bounds bounds)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        Vector3 c = bounds.center, e = bounds.extents;
        Camera cam = Camera;
        for (int i = 0; i < 8; i++)
        {
            Vector3 v = cam.WorldToViewportPoint(c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z));
            x0 = Mathf.Min(x0, v.x); y0 = Mathf.Min(y0, v.y); x1 = Mathf.Max(x1, v.x); y1 = Mathf.Max(y1, v.y);
        }
        return Rect.MinMaxRect(x0, y0, x1, y1);
    }

    GameObject PlayerPrefab(CharacterClass job)
    {
        switch (job)
        {
            case CharacterClass.Warrior: return warriorPrefab;
            case CharacterClass.Mage: return magePrefab;
            case CharacterClass.Archer: return archerPrefab;
        }
        return null;
    }

    GameObject MonsterPrefab(MonsterKind kind)
    {
        switch (kind)
        {
            case MonsterKind.PairHand: return pairHandPrefab;
            case MonsterKind.SignHolder: return signHolderPrefab;
            case MonsterKind.Clown: return clownPrefab;
        }
        return practicePrefab;
    }

    // ── 조회 (Director용) ──
    public CombatActor3D PlayerActor()
    {
        for (int i = 0; i < bindings.Count; i++)
            if (bindings[i].view != null && bindings[i].view.IsPlayer) return Live(bindings[i]);
        return null;
    }

    public CombatActor3D FindActor(CardTarget target)
    {
        if (target == null) return null;
        for (int i = 0; i < bindings.Count; i++)
            if (bindings[i].view != null && !bindings[i].view.IsPlayer && bindings[i].view.monster == target) return Live(bindings[i]);
        return null;
    }

    // 개체 키가 아직 유효한 모델만 돌려준다(소환/웨이브로 life가 바뀐 슬롯의 옛 모델은 null).
    CombatActor3D Live(Binding b)
    {
        if (b.actor == null || b.view == null) return null;
        return b.actor.Life == b.view.Life && b.actor.ActorId == b.view.ActorId ? b.actor : null;
    }

    public bool IsAlive(CombatActor3D actor)
    {
        if (actor == null) return false;
        for (int i = 0; i < bindings.Count; i++)
            if (bindings[i].actor == actor) return Live(bindings[i]) == actor;
        return false;
    }

    public void ForEachActor(System.Action<CombatActor3D> action)
    {
        for (int i = 0; i < bindings.Count; i++)
            if (bindings[i].actor != null) action(bindings[i].actor);
    }

    public void SetOutsideTints()
    {
        for (int i = 0; i < bindings.Count; i++)
        {
            Binding b = bindings[i];
            if (b.actor == null || b.view.IsPlayer) continue;
            b.actor.SetTint(b.view.monster.outsideTurns > 0 ? outsideTint : Color.white);
        }
    }

    // ── 좌표 변환 ──
    // UI 슬롯 점(Canvas 월드) → RawImage rect 정규화(viewport) → 기준 카메라 자세 광선 → 바닥 평면.
    // 클로즈업 중 현재 카메라가 아니라 기준 자세를 쓰므로 모델 기준점이 흔들리지 않는다.
    public bool SlotToGround(Vector3 uiWorldPoint, out Vector3 ground)
    {
        ground = Vector3.zero;
        RectTransform view = ViewRect;
        if (view == null || worldCamera == null) return false;
        Vector3 local = view.InverseTransformPoint(uiWorldPoint);
        Rect r = view.rect;
        if (r.width <= 0 || r.height <= 0) return false;
        float u = (local.x - r.xMin) / r.width;
        float v = (local.y - r.yMin) / r.height;
        float aspect = renderSize.y > 0 ? (float)renderSize.x / renderSize.y : worldCamera.aspect;
        float t = Mathf.Tan(baseFov * 0.5f * Mathf.Deg2Rad);
        Vector3 dir = BaseWorldRotation * new Vector3((u * 2f - 1f) * t * aspect, (v * 2f - 1f) * t, 1f);
        Vector3 origin = BaseWorldPosition;
        float planeY = (worldRoot != null ? worldRoot.position.y : 0f) + groundY;
        if (dir.y > -1e-4f) return false;
        float k = (planeY - origin.y) / dir.y;
        if (k <= 0) return false;
        ground = origin + dir * k;
        return true;
    }

    // 배우 기준점: 구도 override면 슬롯 광선과 고정 깊이 평면(z=actorPlaneZ)의 교점에서 X만 쓰고 y는 바닥.
    // 수평에 가까운 광선의 바닥 교점은 슬롯 y 몇 px에도 깊이가 m 단위로 흔들리므로(배우가 끌려감) 깊이를 3D에서 고정한다.
    public bool SlotToHome(Vector3 uiWorldPoint, out Vector3 home)
    {
        if (!Composing || !composition.fixActorDepth) return SlotToGround(uiWorldPoint, out home);
        home = Vector3.zero;
        Vector2 uv;
        if (!SlotViewport(uiWorldPoint, out uv) || worldCamera == null) return false;
        float aspect = renderSize.y > 0 ? (float)renderSize.x / renderSize.y : worldCamera.aspect;
        float t = Mathf.Tan(baseFov * 0.5f * Mathf.Deg2Rad);
        Vector3 dir = Quaternion.Euler(baseEuler) * new Vector3((uv.x * 2f - 1f) * t * aspect, (uv.y * 2f - 1f) * t, 1f); // worldRoot 로컬
        if (dir.z < 1e-4f) return false;
        float k = (composition.actorPlaneZ - basePosition.z) / dir.z;
        if (k <= 0) return false;
        Vector3 local = basePosition + dir * k;
        local.y = groundY;
        local.z = composition.actorPlaneZ;
        home = worldRoot != null ? worldRoot.TransformPoint(local) : local;
        return true;
    }

    bool SlotViewport(Vector3 uiWorldPoint, out Vector2 uv)
    {
        uv = Vector2.zero;
        RectTransform view = ViewRect;
        if (view == null) return false;
        Vector3 local = view.InverseTransformPoint(uiWorldPoint);
        Rect r = view.rect;
        if (r.width <= 0 || r.height <= 0) return false;
        uv = new Vector2((local.x - r.xMin) / r.width, (local.y - r.yMin) / r.height);
        return true;
    }

    // 3D 월드 점 → UI parent 로컬. 두 경로 공용(Director 데미지 숫자 등): Scene 기반이면 직접 화면 투영, 기존이면 RawImage 경유.
    public bool WorldToUiLocal(Vector3 world, RectTransform parent, out Vector2 local)
    {
        if (SceneBased) return WorldToCanvasLocal(Camera, world, parent, -1f, out local);
        return WorldToRectLocal(worldCamera, ViewRect, world, parent, out local);
    }

    // 직접 렌더: 실제 카메라 WorldToScreenPoint → Canvas(parent) 로컬. 카메라 뒤면 false.
    // offscreenMargin ≥ 0이면 viewport가 [-m, 1+m] 밖일 때도 false. parent의 Canvas 렌더 모드(Overlay/Camera)를 따른다.
    public static bool WorldToCanvasLocal(Camera camera, Vector3 world, RectTransform parent, float offscreenMargin, out Vector2 local)
    {
        local = Vector2.zero;
        if (camera == null || parent == null) return false;
        Vector3 screen = camera.WorldToScreenPoint(world);
        if (screen.z <= camera.nearClipPlane) return false; // 카메라 뒤/근평면 앞
        if (offscreenMargin >= 0f)
        {
            Rect p = camera.pixelRect;
            float mx = p.width * offscreenMargin, my = p.height * offscreenMargin;
            if (screen.x < p.xMin - mx || screen.x > p.xMax + mx || screen.y < p.yMin - my || screen.y > p.yMax + my) return false;
        }
        Canvas c = parent.GetComponentInParent<Canvas>();
        Canvas root = c != null ? c.rootCanvas : null;
        Camera uiCamera = root != null && root.renderMode != RenderMode.ScreenSpaceOverlay ? root.worldCamera : null;
        return RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, new Vector2(screen.x, screen.y), uiCamera, out local);
    }

    // 3D 월드 점 → 현재 카메라 viewport → RawImage rect → parent 로컬. RT 해상도·실제 화면 해상도와 무관하게 일치.
    public static bool WorldToRectLocal(Camera camera, RectTransform viewRect, Vector3 world, RectTransform parent, out Vector2 local)
    {
        local = Vector2.zero;
        if (camera == null || viewRect == null || parent == null) return false;
        Vector3 vp = camera.WorldToViewportPoint(world);
        if (vp.z <= 0f) return false; // 카메라 뒤
        Rect r = viewRect.rect;
        Vector3 inView = new Vector3(r.xMin + vp.x * r.width, r.yMin + vp.y * r.height, 0f);
        Vector3 canvasWorld = viewRect.TransformPoint(inView);
        Vector3 l = parent.InverseTransformPoint(canvasWorld);
        local = new Vector2(l.x, l.y);
        return true;
    }
}
