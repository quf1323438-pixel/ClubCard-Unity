using UnityEngine;

// 배우 한 종의 분리 클립 타이밍 기록. Generated prefab 루트에 붙는다(Builder가 원본 구간 확정 후 연결).
// 모든 *Seconds 값은 "분리된 클립 내부 초"(0=클립 시작)다. 원본 Take 초·normalizedTime과 섞지 않는다.
// 표시 전용: 전투 값/규칙은 읽지도 쓰지도 않는다.
[DisallowMultipleComponent]
public class CombatMotionProfile : MonoBehaviour
{
    [Header("Attack (분리 클립 내부 초)")]
    [Tooltip("투사체/시전 발사 시점. 근접은 0(=발사 없음).")]
    public float attackLaunchSeconds = 0f;
    [Tooltip("무기 접촉 또는 투사체 도달(명중 기준점).")]
    public float attackImpactSeconds = 0.33f;
    [Tooltip("Attack 클립 전체 길이(복귀 포함).")]
    public float attackDurationSeconds = 0.8f;
    [Tooltip("원본 클립 안에 비행 발사체 메시가 있으면 그 렌더러 이름(예 Arrow). Director 절차 발사체와 중복 시 Actor.SetSourceProjectileHidden으로 숨김. 비면 없음.")]
    public string sourceProjectileRenderer = "";
    [Tooltip("발사체형: 대상 거리 계산 전 기본 비행 시간(발사→도달). Director가 거리로 덮어쓸 수 있음.")]
    public float projectileFlightSecondsFallback = 0.2f;

    [Header("Hit (분리 클립 내부 초)")]
    public float hitDurationSeconds = 0.6f;
    [Tooltip("피격 반동 정점(선택). 0이면 미기록.")]
    public float hitPeakSeconds = 0f;

    [Header("원본 근거 기록 (원본 Take 프레임, 끝 포함)")]
    public string sourceFbx = "";
    public float sourceFps = 30f;
    public Vector2Int idleSourceFrames = new Vector2Int(-1, -1);
    public Vector2Int attackSourceFrames = new Vector2Int(-1, -1);
    public Vector2Int hitSourceFrames = new Vector2Int(-1, -1);
    public int attackContactSourceFrame = -1;
    [Tooltip("true=원본에 움직이는 Idle 구간 존재. false=원본 휴지 포즈 유지(새 Idle 추출 아님).")]
    public bool idleIsMovingSource = false;
    [TextArea(2, 6)] public string evidence = "";

    public bool HasLaunch { get { return attackLaunchSeconds > 0f && attackLaunchSeconds < attackImpactSeconds; } }

    // 잘못된 Inspector 값으로 연출이 멈추지 않게 하는 안전 값.
    public float SafeImpact { get { return Mathf.Clamp(attackImpactSeconds, 0f, Mathf.Max(0.05f, attackDurationSeconds)); } }
    public float SafeLaunch { get { return HasLaunch ? attackLaunchSeconds : SafeImpact; } }

    void OnValidate()
    {
        attackLaunchSeconds = Mathf.Max(0f, attackLaunchSeconds);
        attackImpactSeconds = Mathf.Max(0f, attackImpactSeconds);
        attackDurationSeconds = Mathf.Max(0.05f, attackDurationSeconds);
        hitDurationSeconds = Mathf.Max(0.05f, hitDurationSeconds);
        hitPeakSeconds = Mathf.Max(0f, hitPeakSeconds);
    }
}
