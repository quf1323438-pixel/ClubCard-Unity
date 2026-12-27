using System.Collections.Generic;
using System.Text;
using UnityEngine;

// 전투 3D 무대 환경(독립 컴포넌트). 카메라 자세/clip, 무대 크기·배치, 기본 Light 연결을 한곳에서 보유한다.
// - 전투 규칙·선택·피해·커튼 로직을 읽지도 쓰지도 않는다. CombatWorldView(기존 RT/uGUI 합성)만 사용한다.
// - 기존 Generated/Stage/Stage.prefab(FBX+URP Lit 재질)을 런타임에 1회 인스턴스화하고 Stage1(액자)/Stage2(바닥)/Stage3(벽)만 쓴다.
//   나머지 7개 소품은 즉시 버린다(10개 겹침 금지). 재질은 prefab 것을 그대로 공유(복제 없음).
// - 파트는 서로 독립 스케일이다. 바닥 깊이(배우가 서는 구간)와 액자 폭(화면 폭)을 한 균일 스케일로 만족할 수 없기 때문이다.
//   모두 얇은 판이라 파트별 균일 스케일로 왜곡은 없다.
// - Build()는 멱등: 이미 만들어졌으면 지오메트리를 다시 만들지 않고 카메라/Light만 재적용한다(전환 반복에도 객체 누적 없음).
// - 씬/prefab 저장물은 만들지 않는다. 지오메트리는 런타임 컨테이너(편집 모드에서는 DontSave)이고,
//   Light는 StageEnvironmentSetup이 만든 씬 오브젝트를 연결하거나, 없으면 런타임에 만든다.
public class CombatStageEnvironment : MonoBehaviour
{
    [Header("연결")]
    public CombatWorldView world;
    public Camera worldCamera;           // 비우면 world.worldCamera
    public Transform worldRoot;          // 비우면 world.worldRoot. 바닥 y = worldRoot.y + groundY
    public GameObject stagePrefab;       // Assets/Art/Combat3D/Generated/Stage/Stage.prefab

    [Header("Scene 저장 모드 (연결 시 저장 무대 사용, 비우면 기존 런타임 생성)")]
    [Tooltip("연결되면 Build/Rebuild/Clear/OnDestroy가 저장된 무대를 생성·변경·삭제하지 않고 카메라 자세도 쓰지 않는다.")]
    public CombatSceneRig sceneRig;
    [Tooltip("저장 무대 앞면 재질(SceneCombatStageSetup이 생성). 런타임 모드의 PropertyBlock 값을 굽는다.")]
    public Material sceneApronMaterial;
    public const string BakedStageName = "CombatStage_Baked";
    [SerializeField, HideInInspector] float bakedFloorY, bakedWallZ, bakedFrameZ;
    [SerializeField, HideInInspector] Bounds bakedZone;

    [Header("Light 연결 (비우면 런타임 생성)")]
    public Light keyLight;               // 주광(그림자). 기본 Directional 1개
    public Light fillLight;              // 선택. 기본 사용 안 함(PerObject 4칸을 key+spot3에 쓴다)
    public bool useFillLight = false;

    [Header("레이어")]
    public int stageLayer = 30;
    [Tooltip("Main Camera 등 다른 카메라 culling mask에서 stageLayer를 뺀다(런타임, 비저장).")]
    public bool hideLayerFromOtherCameras = true;

    [Header("카메라 자세 (worldRoot 기준) [테스트값, WorldView 기본과 동일]")]
    public bool applyCameraPose = true;
    public Vector3 cameraPosition = new Vector3(0, 1.6f, -10f);
    public Vector3 cameraEuler = new Vector3(4f, 0, 0);
    public float cameraFov = 30f;
    public float nearClip = 0.1f;
    public float minFarClip = 100f;
    public Color backdropColor = new Color(0.04f, 0.035f, 0.06f, 1f); // 불투명. 무대 밖 빈 곳이 투명 구멍(2D 배경 비침)이 되지 않게

    [Header("무대 배치 [테스트값]")]
    public Vector3 stageOffset = Vector3.zero;     // 컨테이너 로컬 이동(worldRoot 기준)
    [Tooltip("FBX 원본 정면은 +Z(객석이 +Z). 카메라가 -Z에서 +Z를 보므로 180.")]
    public float stageYaw = 180f;
    public float floorSurfaceOffset = 0f;          // 바닥 표면 미세 조정(m). 발 접지가 뜨거나 파묻히면 조정
    public float wallGap = 4f;                     // 가장 먼 배우 뒤 벽까지 거리(m)
    public float fallbackActorMaxZ = 10f;          // 슬롯 투영 실패 시 가장 먼 배우 z(로컬)
    public float floorFrontMargin = 7f;            // 기준 카메라 하단 광선 접지점보다 바닥을 더 앞으로(m)
    public float coverageMargin = 2.2f;            // 바닥/벽 폭 여유(클로즈업 좌우 이동 대비)
    public float wallHeightMargin = 1.4f;
    [Tooltip("뒷벽 그림의 화면 폭 배율. 바닥 coverageMargin과 분리: 커지면 그림이 확대됩니다.")]
    public float wallWidthFill = 2.2f;
    [Tooltip("커튼/기둥 프레임 높이 배율. 폭과 별도로 조절합니다.")]
    public float frameHeightScale = 1f;
    public bool showFrame = true, showFloor = true, showWall = true;
    public bool flipWall = false;                  // 벽 앞면이 반대면 true(Stage3 법선 미확인)
    [Tooltip("액자 폭 = 기준 화면 폭 × 이 값. 1이면 좌우 커튼이 화면 가장자리에 걸림.")]
    public float frameFill = 1.65f;
    public float frameDepthOffset = 0.5f;          // 접지 하단점 기준 액자 위치(m, 안쪽으로)
    [Tooltip("카메라가 액자 평면 근처까지 오면(클로즈업) 액자를 끈다(관통 깜박임 방지).")]
    public float frameHideMargin = 0.4f;

    [Header("무대 앞 끝/앞면 (CombatComposition이 채움) [시험값]")]
    [Tooltip("켜면 바닥 앞 끝을 배우 앞 apronDepth에서 자르고 그 아래 무대 앞면을 둔다(바닥 노출 감소). 액자도 앞 끝 기준.")]
    public bool useApron = false;
    public float apronDepth = 1.8f;
    public float apronDrop = 3f;
    public Color apronTint = new Color(0.22f, 0.13f, 0.09f, 1f);
    public float apronFrameOffset = 0.3f;          // 앞 끝 기준 액자 z(+면 안쪽)
    public float frameYOffset = 0f;
    public float apronTopLift = 0.12f;             // 앞면 상단을 바닥 위로 겹침(바닥 앞끝과의 가로 틈 제거)
    public float apronBackDepth = 0.8f;            // 앞면 상자 뒤쪽(바닥 밑) 두께
    [Tooltip("Stage2 아틀라스 중 나무 조각만 샘플링(_BaseMap_ST: 배율xy, 오프셋zw). 원본 재질은 그대로.")]
    public Vector4 apronWoodST = new Vector4(0.28f, 0.8f, 0.59f, 0.02f);

    [Header("조명 [테스트값]")]
    public Vector3 keyEuler = new Vector3(50f, -25f, 0f);
    public Color keyColor = new Color(1f, 0.95f, 0.86f);
    public float keyIntensity = 1.1f;
    public float keyShadowStrength = 0.8f;
    public Vector3 fillEuler = new Vector3(20f, 160f, 0f);
    public Color fillColor = new Color(0.7f, 0.78f, 1f);
    public float fillIntensity = 0.25f;

    // ── 읽기 전용 상태 ──
    public bool IsBuilt { get { return Saved() != null; } }
    public Transform Container { get { GameObject c = Saved(); return c != null ? c.transform : null; } }

    // Scene 모드는 Build 전이라도 저장 무대를 찾아 반환한다.
    GameObject Saved()
    {
        if (container == null && SceneBased && sceneRig.stageRoot != null)
        {
            Transform b = sceneRig.stageRoot.Find(BakedStageName);
            if (b != null) container = b.gameObject;
        }
        return container;
    }
    public int StageMask { get { return 1 << stageLayer; } }
    public bool SceneBased { get { return sceneRig != null; } }
    public float FloorLocalY { get; private set; }
    public float WallLocalZ { get; private set; }
    public float FrameLocalZ { get; private set; }
    public Bounds ActorZoneLocal { get; private set; }
    public float FloorWorldY { get { return worldRoot != null ? worldRoot.TransformPoint(new Vector3(0, FloorLocalY, 0)).y : FloorLocalY; } }
    public string LastBuildReport { get; private set; }

    GameObject container, frameRoot;
    Bounds bakeZoneOverride; bool useBakeZone;
    float frameHideLocalZ;
    bool visible = true;
    readonly List<Light> createdLights = new List<Light>();
    readonly List<Light> extraSpots = new List<Light>();

    Camera Cam { get { return SceneBased ? sceneRig.battleCamera : worldCamera != null ? worldCamera : (world != null ? world.worldCamera : null); } }
    Transform Root { get { return SceneBased ? sceneRig.stageRoot : worldRoot != null ? worldRoot : (world != null ? world.worldRoot : null); } }

    // ───────── 공개 API ─────────
    // 멱등. 무대가 없으면 만들고, 카메라/Light는 매번 재적용한다. 성공 여부 반환.
    public bool Build()
    {
        if (SceneBased) return AdoptSceneStage();
        if (world != null) { if (worldCamera == null) worldCamera = world.worldCamera; if (worldRoot == null) worldRoot = world.worldRoot; }
        if (Cam == null || Root == null) { Debug.LogWarning("[CombatStageEnvironment] 카메라/worldRoot 없음 → 무대 미생성"); return false; }
        if (container == null)
        {
            if (stagePrefab == null) { Debug.LogWarning("[CombatStageEnvironment] stagePrefab 없음 → 무대 미생성"); return false; }
            ApplyCamera(); // 배치 계산이 쓰는 자세를 먼저 확정
            BuildGeometry();
            ApplyCamera(); // 벽 거리에 맞춘 far clip 재계산
        }
        else ApplyCamera();
        ApplyLights();
        if (Application.isPlaying && hideLayerFromOtherCameras) HideFromOtherCameras();
        return container != null;
    }

    public void Rebuild()
    {
        if (SceneBased) { Debug.LogWarning("[CombatStageEnvironment] Scene 저장 모드: 저장 무대는 재생성하지 않습니다(참조만 갱신)."); container = null; Build(); return; }
        Clear(); Build();
    }

    public void Clear()
    {
        // Scene 모드에서 container는 저장물이므로 참조만 놓는다(삭제 금지).
        if (container != null && !SceneBased) Kill(container);
        container = null;
        frameRoot = null;
    }

    // Scene 모드: 저장된 무대를 찾아 참조만 연결. 생성/배치/카메라 쓰기 없음. Light만 기존대로.
    bool AdoptSceneStage()
    {
        Transform root = Root;
        Transform baked = root != null ? root.Find(BakedStageName) : null;
        if (baked == null) { Debug.LogWarning("[CombatStageEnvironment] Scene 모드인데 저장 무대 없음: SceneCombatStageSetup.Install 필요(자동 생성 안 함)"); container = null; return false; }
        container = baked.gameObject;
        Transform f = baked.Find("Frame");
        frameRoot = f != null ? f.gameObject : null;
        FloorLocalY = bakedFloorY; WallLocalZ = bakedWallZ; FrameLocalZ = bakedFrameZ; ActorZoneLocal = bakedZone;
        frameHideLocalZ = frameRoot != null ? FramePlaneZ(frameRoot) - frameHideMargin : float.MaxValue;
        ApplyLights(); // 저장 Light는 마스크/레이어/표시만. 무대·Light Transform 재배치 없음
        // 카메라 마스크 정리는 Rig(명시 대상)가 담당. 전체 카메라 일괄 처리 안 함.
        return true;
    }

    // 액자 Renderer 중심의 Root 로컬 z(수동 이동을 따라감).
    float FramePlaneZ(GameObject frame)
    {
        Renderer[] rs = frame.GetComponentsInChildren<Renderer>(true);
        if (rs.Length == 0) return bakedFrameZ;
        Bounds b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
        return Root.InverseTransformPoint(b.center).z;
    }

    // Editor 전용 1회 굽기(SceneCombatStageSetup). 현재 구도 값(cameraPosition/Euler/Fov·apron 등)으로 parent 아래 정적 무대를 만든다.
    // DontSave 없음, 앞면은 sceneApronMaterial(있으면) 사용. 기존 런타임 container 상태는 건드리지 않는다.
    public GameObject BakeStatic(Transform parent, Bounds actorZone)
    {
        bakeZoneOverride = actorZone; useBakeZone = true;
        if (stagePrefab == null || parent == null) return null;
        GameObject prevC = container, prevF = frameRoot;
        float prevHide = frameHideLocalZ;
        container = null;
        BuildGeometry(parent, true);
        GameObject baked = container;
        if (baked != null)
        {
            baked.name = BakedStageName;
            baked.SetActive(true);
            bakedFloorY = FloorLocalY; bakedWallZ = WallLocalZ; bakedFrameZ = FrameLocalZ; bakedZone = ActorZoneLocal;
        }
        container = prevC; frameRoot = prevF; frameHideLocalZ = prevHide; useBakeZone = false;
        return baked;
    }

    public void SetVisible(bool on)
    {
        visible = on;
        if (container != null && !SceneBased) container.SetActive(on); // Scene 모드 표시 여부는 Rig 카메라가 결정
        if (keyLight != null) keyLight.enabled = on;
        if (fillLight != null) fillLight.enabled = on && useFillLight;
        for (int i = 0; i < extraSpots.Count; i++) if (extraSpots[i] != null) extraSpots[i].enabled = on;
    }

    // 추가 spot(Lighting 담당이 자체 풀을 쓰면 불필요). stageLayer만 비추고, 파괴는 ReleaseSpot/OnDestroy.
    public Light AddSpot(string lightName, Vector3 localPosition, Vector3 localLookAt, float intensity, float range, float spotAngle, Color color, bool shadows)
    {
        Transform root = Root;
        GameObject go = new GameObject(lightName);
        go.layer = stageLayer;
        go.transform.SetParent(root, false);
        go.transform.localPosition = localPosition;
        go.transform.localRotation = Quaternion.LookRotation((localLookAt - localPosition).normalized, Vector3.up);
        Light l = go.AddComponent<Light>();
        l.type = LightType.Spot; l.intensity = intensity; l.range = range; l.spotAngle = spotAngle; l.color = color;
        l.shadows = shadows ? LightShadows.Soft : LightShadows.None;
        l.cullingMask = StageMask;
        extraSpots.Add(l);
        return l;
    }

    public void ReleaseSpot(Light l)
    {
        if (l == null) return;
        extraSpots.Remove(l);
        Kill(l.gameObject);
    }

    public static void SetLayerRecursive(GameObject go, int layer)
    {
        if (go == null) return;
        Transform[] all = go.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++) all[i].gameObject.layer = layer;
    }

    void OnDestroy()
    {
        Clear();
        for (int i = 0; i < createdLights.Count; i++) if (createdLights[i] != null) Kill(createdLights[i].gameObject);
        createdLights.Clear();
        for (int i = 0; i < extraSpots.Count; i++) if (extraSpots[i] != null) Kill(extraSpots[i].gameObject);
        extraSpots.Clear();
    }

    void LateUpdate()
    {
        if (frameRoot == null || !visible) return;
        Camera cam = Cam;
        if (cam != null) UpdateFrameVisibility(cam.transform.position);
    }

    void UpdateFrameVisibility(Vector3 cameraWorldPos)
    {
        if (frameRoot == null || Root == null) return;
        bool show = showFrame && Root.InverseTransformPoint(cameraWorldPos).z < frameHideLocalZ;
        if (frameRoot.activeSelf != show) frameRoot.SetActive(show);
    }

    // ───────── 카메라 ─────────
    void ApplyCamera()
    {
        Camera cam = Cam;
        if (cam == null) return;
        if (applyCameraPose && world != null)
        {
            world.basePosition = cameraPosition;
            world.baseEuler = cameraEuler;
            world.baseFov = cameraFov;
        }
        cam.nearClipPlane = nearClip;
        cam.farClipPlane = Mathf.Max(minFarClip, WallLocalZ - cameraPosition.z + 30f);
        cam.cullingMask |= StageMask;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = backdropColor; // 불투명. MeasureEmptyFraction은 일시적으로 투명으로 바꿔 측정
    }

    void HideFromOtherCameras()
    {
        Camera mine = Cam;
        Camera[] all = Camera.allCameras;
        for (int i = 0; i < all.Length; i++)
            if (all[i] != mine) all[i].cullingMask &= ~StageMask;
    }

    // ───────── 지오메트리 ─────────
    void BuildGeometry() { BuildGeometry(Root, false); }

    void BuildGeometry(Transform root, bool persistent)
    {
        StringBuilder log = new StringBuilder("[CombatStageEnvironment] Build" + (persistent ? " (Scene 저장 굽기)" : "") + "\n");
        float tanY = Mathf.Tan(cameraFov * 0.5f * Mathf.Deg2Rad);
        float aspect = world != null && world.renderSize.y > 0 ? (float)world.renderSize.x / world.renderSize.y : 16f / 9f;
        float tanX = tanY * aspect;
        Quaternion q = Quaternion.Euler(cameraEuler);
        float groundY = (world != null ? world.groundY : 0f) + floorSurfaceOffset;
        FloorLocalY = groundY;

        // 기준 카메라 하단/상단 광선. 하단 광선이 바닥에 닿는 z = 화면에 보이는 가장 가까운 바닥.
        Vector3 down = q * new Vector3(0, -tanY, 1f), up = q * new Vector3(0, tanY, 1f);
        float zNear = down.y < -1e-4f ? cameraPosition.z + down.z * ((groundY - cameraPosition.y) / down.y) : cameraPosition.z + 5f;
        float riseTop = up.z > 1e-4f ? up.y / up.z : 0.2f; // 전방 1m당 상단 광선 높이

        // 배우 구간(슬롯 투영). 실패하면 기본값.
        Bounds zone = default(Bounds);
        bool haveZone = useBakeZone ? true : world != null && world.TryGetSlotGroundBounds(out zone);
        if (useBakeZone) zone = bakeZoneOverride;
        if (!haveZone) zone = new Bounds(new Vector3(0, groundY, fallbackActorMaxZ * 0.5f), new Vector3(8f, 0, fallbackActorMaxZ));
        ActorZoneLocal = zone;
        float zMax = haveZone ? zone.max.z : fallbackActorMaxZ;
        // 구도(apron) 모드는 배우 평면 기준 gap을 그대로(최소 6 클램프가 gap을 먹었다). 기존 모드는 종전 클램프 유지.
        float wallZ = useApron ? zMax + Mathf.Max(0.5f, wallGap) : Mathf.Clamp(zMax + wallGap, 6f, 80f);
        float floorFrontZ = Mathf.Min(zNear, haveZone ? zone.min.z : zNear) - floorFrontMargin;
        if (useApron) floorFrontZ = (haveZone ? zone.min.z : 0f) - apronDepth;
        WallLocalZ = wallZ;
        float wallDist = wallZ - cameraPosition.z;
        float widthReq = 2f * tanX * wallDist * coverageMargin;
        float heightReq = (cameraPosition.y + wallDist * riseTop - groundY) * wallHeightMargin;
        log.AppendLine("camera zNear=" + zNear.ToString("0.00") + " actorZone=" + (haveZone ? zone.ToString() : "(fallback)") + " wallZ=" + wallZ.ToString("0.0") + " floorFrontZ=" + floorFrontZ.ToString("0.0"));

        // 인스턴스 → 파트 3개만 추출
        GameObject inst = Instantiate(stagePrefab);
        inst.name = "StagePrefabInstance";
        Transform t1 = FindByName(inst.transform, "SM Prop Stage1"), t2 = FindByName(inst.transform, "SM Prop Stage2"), t3 = FindByName(inst.transform, "SM Prop Stage3");

        container = new GameObject("CombatStageEnvironment_Runtime");
        if (!Application.isPlaying && !persistent) container.hideFlags = HideFlags.DontSave;
        container.transform.SetParent(root, false);
        container.transform.localPosition = stageOffset;
        container.transform.localRotation = Quaternion.identity;
        Quaternion yaw = Quaternion.Euler(0, stageYaw, 0);
        Quaternion wallYaw = Quaternion.Euler(0, flipWall ? stageYaw + 180f : stageYaw, 0);

        float floorRawY = 0f;
        // 바닥 (Stage2): 깊이/폭 둘 중 큰 요구를 만족하는 균일 스케일. 앞 가장자리는 floorFrontZ 고정, 뒤는 벽 뒤로 넘어가도 가려진다.
        if (t2 != null)
        {
            Bounds b = Prepare(t2.gameObject);
            floorRawY = b.min.y;
            float s = Mathf.Max((wallZ - floorFrontZ) / Mathf.Max(1e-3f, b.size.z), widthReq / Mathf.Max(1e-3f, b.size.x));
            Vector3 anchor = new Vector3(b.center.x, b.min.y, b.center.z);
            Vector3 target = new Vector3(0, groundY, floorFrontZ + s * b.size.z * 0.5f);
            GameObject part = Place("Floor", t2, yaw, s, anchor, target);
            part.SetActive(showFloor);
            SetShadowing(part, false);
            log.AppendLine("floor raw=" + b.size.ToString("0") + " scale=" + s.ToString("0.00000") + " world=" + (b.size * s).ToString("0.0"));
        }
        else log.AppendLine("[WARN] SM Prop Stage2(바닥) 없음");

        // 벽 (Stage3): 바닥 높이에서 시작, 폭/높이 요구 중 큰 쪽.
        if (t3 != null)
        {
            Bounds b = Prepare(t3.gameObject);
            float wallWidth = 2f * tanX * wallDist * Mathf.Max(1f, wallWidthFill);
            float s = Mathf.Max(wallWidth / Mathf.Max(1e-3f, b.size.x), heightReq / Mathf.Max(1e-3f, b.size.y));
            Vector3 anchor = new Vector3(b.center.x, t2 != null ? floorRawY : b.min.y, b.center.z); // 바닥과 같은 원본 높이선
            GameObject part = Place("Wall", t3, wallYaw, s, anchor, new Vector3(0, groundY, wallZ));
            part.SetActive(showWall);
            SetShadowing(part, false);
            log.AppendLine("wall raw=" + b.size.ToString("0") + " scale=" + s.ToString("0.00000") + " world=" + (b.size * s).ToString("0.0") + " flip=" + flipWall);
        }
        else log.AppendLine("[WARN] SM Prop Stage3(벽) 없음");

        // 액자 (Stage1): 기준 화면 폭에 맞춘다. 바닥 접지 하단점 바로 안쪽.
        if (t1 != null)
        {
            Bounds b = Prepare(t1.gameObject);
            float frameZ = useApron ? floorFrontZ + apronFrameOffset : zNear + frameDepthOffset;
            FrameLocalZ = frameZ;
            frameHideLocalZ = frameZ - frameHideMargin;
            float width = 2f * tanX * Mathf.Max(0.5f, frameZ - cameraPosition.z) * frameFill;
            float s = width / Mathf.Max(1e-3f, b.size.x);
            Vector3 anchor = new Vector3(b.center.x, t2 != null ? floorRawY : b.min.y, b.center.z);
            GameObject part = Place("Frame", t1, yaw, s, anchor, new Vector3(0, groundY + frameYOffset, frameZ));
            Vector3 frameScale = new Vector3(s, s * Mathf.Max(0.1f, frameHeightScale), s);
            part.transform.localScale = frameScale;
            part.transform.localPosition = new Vector3(0, groundY + frameYOffset, frameZ) - yaw * Vector3.Scale(anchor, frameScale);
            frameRoot = part;
            part.SetActive(showFrame);
            SetShadowing(part, false); // 액자 그림자가 배우 구간 바닥을 덮지 않게
            log.AppendLine("frame raw=" + b.size.ToString("0") + " scale=" + s.ToString("0.00000") + " world=" + (b.size * s).ToString("0.0") + " z=" + frameZ.ToString("0.0"));
        }
        else log.AppendLine("[WARN] SM Prop Stage1(액자) 없음");

        if (useApron) BuildApron(t2, groundY, floorFrontZ, widthReq, log, persistent);

        // 나머지 소품 즉시 폐기(파트는 이미 컨테이너로 옮겨짐)
        Kill(inst);
        SetLayerRecursive(container, stageLayer);
        container.SetActive(visible);
        LastBuildReport = log.ToString();
        Debug.Log(LastBuildReport);
    }

    // 무대 앞면: 바닥 재질을 공유한 얇은 상자(재질 복제 없음, 색은 PropertyBlock). 앞 끝 바로 아래로 apronDrop만큼.
    void BuildApron(Transform floorSrc, float groundY, float frontZ, float width, StringBuilder log, bool persistent)
    {
        GameObject face = GameObject.CreatePrimitive(PrimitiveType.Cube);
        face.name = "ApronFace";
        Collider c = face.GetComponent<Collider>();
        if (c != null) Kill(c);
        face.transform.SetParent(container.transform, false);
        // 앞면은 frontZ, 뒤로 apronBackDepth만큼 바닥 밑으로 두껍게, 상단은 바닥 위 apronTopLift까지(틈 겹침).
        float thick = Mathf.Max(0.1f, apronBackDepth);
        float height = apronDrop + Mathf.Max(0f, apronTopLift);
        face.transform.localPosition = new Vector3(0, groundY + apronTopLift - height * 0.5f, frontZ + thick * 0.5f);
        face.transform.localRotation = Quaternion.identity;
        face.transform.localScale = new Vector3(Mathf.Max(width, 1f), height, thick);
        Renderer r = face.GetComponent<Renderer>();
        Renderer src = floorSrc != null ? floorSrc.GetComponentInChildren<Renderer>(true) : null;
        if (persistent && sceneApronMaterial != null) r.sharedMaterial = sceneApronMaterial; // 값은 재질 asset에 저장(MPB 없음)
        else
        {
        if (src != null) r.sharedMaterial = src.sharedMaterial;
        MaterialPropertyBlock mpb = new MaterialPropertyBlock();
        mpb.SetColor("_BaseColor", apronTint);
        mpb.SetColor("_Color", apronTint);
        mpb.SetVector("_BaseMap_ST", apronWoodST);
        r.SetPropertyBlock(mpb);
        }
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        log.AppendLine("apron frontZ=" + frontZ.ToString("0.00") + " drop=" + apronDrop.ToString("0.0") + " lift=" + apronTopLift.ToString("0.00") + " back=" + apronBackDepth.ToString("0.00") + " width=" + width.ToString("0.0") + " mat=" + (src != null ? src.sharedMaterial.name : "(기본)"));
    }

    // 활성화 후 월드 AABB(원본 크기, 인스턴스는 원점·단위 변환). 파트 안 모든 Renderer 포함.
    static Bounds Prepare(GameObject go)
    {
        go.SetActive(true);
        Renderer[] rs = go.GetComponentsInChildren<Renderer>(true);
        Bounds b = new Bounds(go.transform.position, Vector3.zero);
        bool first = true;
        for (int i = 0; i < rs.Length; i++)
        {
            rs[i].enabled = true;
            if (first) { b = rs[i].bounds; first = false; } else b.Encapsulate(rs[i].bounds);
        }
        return b;
    }

    // 원본 점 anchor → 컨테이너 로컬 target. 파트 루트는 원점이고 FBX 인스턴스가 그 자식이므로 pos = target - rot * (anchor * s).
    GameObject Place(string partName, Transform fbx, Quaternion rot, float scale, Vector3 anchor, Vector3 target)
    {
        GameObject part = new GameObject(partName);
        part.transform.SetParent(container.transform, false);
        fbx.SetParent(part.transform, true);
        part.transform.localScale = Vector3.one * scale;
        part.transform.localRotation = rot;
        part.transform.localPosition = target - rot * (anchor * scale);
        return part;
    }

    static void SetShadowing(GameObject go, bool cast)
    {
        Renderer[] rs = go.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < rs.Length; i++)
        {
            rs[i].shadowCastingMode = cast ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
            rs[i].receiveShadows = true;
        }
    }

    static Transform FindByName(Transform root, string n)
    {
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++) if (all[i].name == n) return all[i];
        return null;
    }

    // ───────── Light ─────────
    void ApplyLights()
    {
        Transform root = Root;
        bool keepSceneLight = SceneBased && keyLight != null; // 저장된 Scene Light의 수동값 보존: 마스크/레이어/표시만
        if (keyLight == null) keyLight = MakeLight("Stage Key Light"); // 연결이 없을 때만(런타임 비저장, OnDestroy에서 정리)
        if (keepSceneLight)
        {
            keyLight.cullingMask = StageMask;
            keyLight.gameObject.layer = stageLayer;
            keyLight.enabled = visible;
            if (fillLight != null) { fillLight.cullingMask = StageMask; fillLight.enabled = visible && useFillLight; }
            return;
        }
        keyLight.type = LightType.Directional;
        keyLight.transform.localRotation = Quaternion.Euler(keyEuler);
        keyLight.color = keyColor;
        keyLight.intensity = keyIntensity;
        keyLight.shadows = LightShadows.Soft;
        keyLight.shadowStrength = keyShadowStrength;
        keyLight.cullingMask = StageMask;
        keyLight.gameObject.layer = stageLayer;
        keyLight.enabled = visible;

        if (useFillLight)
        {
            if (fillLight == null) fillLight = MakeLight("Stage Fill Light");
            fillLight.type = LightType.Directional;
            fillLight.transform.localRotation = Quaternion.Euler(fillEuler);
            fillLight.color = fillColor;
            fillLight.intensity = fillIntensity;
            fillLight.shadows = LightShadows.None;
            fillLight.cullingMask = StageMask;
            fillLight.gameObject.layer = stageLayer;
            fillLight.enabled = visible;
        }
        else if (fillLight != null) fillLight.enabled = false; // 기본은 끔: 추가 라이트 PerObject 4칸 절약
    }

    Light MakeLight(string n)
    {
        GameObject go = new GameObject(n);
        if (!Application.isPlaying) go.hideFlags = HideFlags.DontSave;
        go.transform.SetParent(Root, false);
        Light l = go.AddComponent<Light>();
        createdLights.Add(l);
        return l;
    }

    // ───────── 검증 (Play 중 PM 호출) ─────────
    // 지정 자세로 작은 RT에 렌더해 알파 0인 픽셀(=아무것도 안 그려진 빈 곳) 비율을 돌려준다. 0이어야 한다. 카메라 상태는 복구.
    public float MeasureEmptyFraction(Vector3 worldPos, Quaternion worldRot, float fov, int w = 192, int h = 108)
    {
        Camera cam = Cam;
        if (cam == null) return -1f;
        RenderTexture prevRT = cam.targetTexture;
        Vector3 prevPos = cam.transform.position; Quaternion prevRot = cam.transform.rotation;
        float prevFov = cam.fieldOfView; Color prevBg = cam.backgroundColor;
        RenderTexture tmp = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32);
        RenderTexture prevActive = RenderTexture.active;
        Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        float empty = -1f;
        try
        {
            cam.targetTexture = tmp;
            cam.transform.SetPositionAndRotation(worldPos, worldRot);
            cam.fieldOfView = fov;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            UpdateFrameVisibility(worldPos);
            cam.Render();
            RenderTexture.active = tmp;
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            Color32[] px = tex.GetPixels32();
            int n = 0;
            for (int i = 0; i < px.Length; i++) if (px[i].a < 250) n++;
            empty = px.Length > 0 ? (float)n / px.Length : -1f;
        }
        finally
        {
            RenderTexture.active = prevActive;
            cam.targetTexture = prevRT;
            cam.transform.SetPositionAndRotation(prevPos, prevRot);
            cam.fieldOfView = prevFov;
            cam.backgroundColor = prevBg;
            UpdateFrameVisibility(prevPos);
            RenderTexture.ReleaseTemporary(tmp);
            Kill(tex);
        }
        return empty;
    }

    // 기본 자세 + 배우 구간 모서리/중앙을 향한 합성 클로즈업(FOV 배율 0.5/0.7, 거리 4/7m)의 빈 비율. worst를 함께 보고.
    public string ValidateCoverage(out float worst)
    {
        worst = 0f;
        Camera cam = Cam;
        if (cam == null || Root == null || !IsBuilt) return "환경 미생성";
        StringBuilder sb = new StringBuilder("coverage(빈 픽셀 비율, 0이어야 함)\n");
        Quaternion baseRot = world != null ? world.BaseWorldRotation : cam.transform.rotation;
        Vector3 basePos = world != null ? world.BaseWorldPosition : cam.transform.position;
        float baseFov = world != null ? world.baseFov : cam.fieldOfView;
        float e = MeasureEmptyFraction(basePos, baseRot, baseFov);
        worst = Mathf.Max(worst, e);
        sb.AppendLine("  기본: " + e.ToString("0.0000"));
        Bounds z = ActorZoneLocal;
        Vector3[] targets = {
            new Vector3(z.center.x, 1f, z.center.z), new Vector3(z.min.x, 1f, z.min.z), new Vector3(z.max.x, 1f, z.min.z),
            new Vector3(z.min.x, 1f, z.max.z), new Vector3(z.max.x, 1f, z.max.z) };
        float[] scales = { 0.5f, 0.7f }, dists = { 4f, 7f };
        for (int t = 0; t < targets.Length; t++)
            for (int si = 0; si < scales.Length; si++)
                for (int di = 0; di < dists.Length; di++)
                {
                    Vector3 tw = Root.TransformPoint(targets[t]);
                    Vector3 pos = tw - baseRot * Vector3.forward * dists[di];
                    float f = MeasureEmptyFraction(pos, baseRot, baseFov * scales[si]);
                    worst = Mathf.Max(worst, f);
                    sb.AppendLine("  클로즈업 t" + t + " fov×" + scales[si] + " d" + dists[di] + ": " + f.ToString("0.0000"));
                }
        sb.AppendLine("worst=" + worst.ToString("0.0000"));
        return sb.ToString();
    }

    static void Kill(Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
    }
}
