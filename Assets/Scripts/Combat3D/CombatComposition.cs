using UnityEngine;

// 기본 전투 구도(카메라/무대 깊이/배우 크기) 시험값 한곳. 3D만 바꾼다: UI RectTransform·표찰 offset·손패·커튼·Light는 건드리지 않는다.
// CombatWorldView.OnEnable이 Bind/환경 Build 전에 Apply()를 부른다. 컴포넌트를 끄면(enabled=false) 기존 구도 그대로.
// 기준(1920×1080 계산): 발 화면 y≈690(슬롯 footY -150), 2m 머리 앵커 y≈327 → HP/의도 표찰 화면 위치가 기존과 같다.
//   pitch p, FOV f에서 발/머리 두 점을 맞추면 h≈1.05m, 거리≈12.9m(f=26,p=1). 표찰 고정 조건은 FOV와 무관하고 h/p에만 묶인다.
public class CombatComposition : MonoBehaviour
{
    [Tooltip("클로즈업 pitch를 0으로 고정할 Director(선택)")]
    public CombatPresentationDirector director;

    [Header("기준 카메라 (worldRoot 로컬) [시험값]")]
    public Vector3 cameraPosition = new Vector3(0f, 1.05f, -12.9f);
    [Tooltip("정면 고정: yaw/roll은 0으로 강제. pitch(아래로 +)만.")]
    public float cameraPitch = 1f;
    public float cameraFov = 26f;

    [Header("배우 깊이 override")]
    [Tooltip("켜면 배우 z를 이 평면에 고정하고 X만 UI 슬롯 광선에서 읽는다(드롭 판정 정렬 유지). 끄면 기존 바닥 광선 교점.")]
    public bool fixActorDepth = true;
    public float actorPlaneZ = 0f;

    [Header("모델 크기 (표찰 HeadAnchor 2m는 그대로) [시험값]")]
    public float playerScale = 1f;
    public float pairHandScale = 0.80f;
    public float signHolderScale = 0.78f;
    public float clownScale = 0.82f;
    public float otherMonsterScale = 1f;

    [Header("무대 단면 [시험값]")]
    public float wallGap = 2f;              // 가장 먼 배우 → 뒷벽(m). 뒤 바닥 노출량
    public bool useApron = true;            // 배우 앞 무대 끝 + 앞면(바닥 노출 감소)
    public float apronDepth = 3.2f;         // 배우 → 무대 앞 끝(m)
    public float apronDrop = 3f;            // 무대 앞면 높이(바닥 아래로, m). 화면 하단까지 덮을 것
    public Color apronTint = new Color(0.6f, 0.4f, 0.27f, 1f);
    public float frameDepthOffset = 0.3f;   // 무대 앞 끝 기준 액자(m, +면 안쪽)
    public float frameYOffset = 0f;         // 액자 상하 미세(m)

    [Header("클로즈업 (정면 제한)")]
    public float closeupMinCameraY = 0.6f;  // 바닥 아래로 내려가 무대 앞면이 발을 가리지 않게(로컬 y)

    public float ScaleFor(bool isPlayer, int kind)
    {
        if (isPlayer) return playerScale;
        switch ((MonsterKind)kind)
        {
            case MonsterKind.PairHand: return pairHandScale;
            case MonsterKind.SignHolder: return signHolderScale;
            case MonsterKind.Clown: return clownScale;
        }
        return otherMonsterScale;
    }

    // OnEnable 순서와 무관하게 판단(같은 오브젝트의 WorldView.OnEnable에서 불림).
    public bool Active { get { return enabled && gameObject.activeInHierarchy; } }

    public Vector3 CameraEuler { get { return new Vector3(cameraPitch, 0f, 0f); } }

    // WorldView 기준 자세 + 환경 단면 + Director 클로즈업 pitch. 지오메트리가 이미 있으면 env.Rebuild()가 필요(PM API가 처리).
    public void Apply(CombatWorldView world, CombatStageEnvironment env)
    {
        if (!Active) return;
        if (world != null)
        {
            world.basePosition = cameraPosition;
            world.baseEuler = CameraEuler;
            world.baseFov = cameraFov;
        }
        if (env != null)
        {
            env.cameraPosition = cameraPosition;
            env.cameraEuler = CameraEuler;
            env.cameraFov = cameraFov;
            env.wallGap = wallGap;
            env.useApron = useApron;
            env.apronDepth = apronDepth;
            env.apronDrop = apronDrop;
            env.apronTint = apronTint;
            env.apronFrameOffset = frameDepthOffset;
            env.frameYOffset = frameYOffset;
        }
        if (director != null) director.closeupExtraPitch = 0f; // 클로즈업 = 기준(정면) 회전 그대로
    }
}
