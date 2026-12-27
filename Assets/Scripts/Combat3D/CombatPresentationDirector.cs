using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// 전투 연출 담당.
// ■ 대표 직접 카드(deferredCardIds, 기본 전사 001~005): impact-commit
//   HandManager.UseCard 입구 검증 → ReserveCardUse로 예약(카드 숨김·입력 잠금·Busy) → 공격 모션 →
//   타격 시점(AnimationEvent AttackImpact 또는 impactFallback 중 먼저) → once-guard → HandManager.CommitReservedCard
//   (= 기존 UseCardCore: 비용·피해·카드 이동·턴 종료 요청 1회) → 피격 표시 → 복귀.
//   미확정 상태로 취소/타임아웃/전투 종료되면 카드·비용 그대로(표시만 복구). 확정 뒤 취소는 롤백 없이 화면만 복구.
// ■ 그 밖의 카드(광역·자동·보조·다른 직업 대상 카드): 기존 즉시 규칙 + 짧은 피격 표시(카메라 이동·입력 잠금 없음).
// ■ 몬스터 공격 행동: TurnManager가 BeginEnemyWindup → 타격 시점까지 대기 → Act() 단일 호출(다단 타격·DOT 행동당 1회 그대로)
//   → NotifyEnemyActed → 피격 표시. 지원·준비·방어·행동 불가는 공격 모션 없이 즉시 Act().
// IsBusy 동안 TurnManager는 전투 종료·웨이브·턴 종료·다음 몬스터 행동을 보류한다. 하드 타임아웃 후 반드시 해제.
// ■ 2026-12-09 양방향 클로즈업(공통 흐름, 카드·몬스터 동일):
//   조명 전조 → 두 배우 연출 오프셋(빈 공간 압축, 실제 슬롯/판정 불변) + 비참여 배우 tint + 배경 Renderer MPB 약dim → 줌인 →
//   카메라 안정 → 준비/공격(MotionProfile 접촉·발사 초, 없으면 기존 테스트값) → 명중 1프레임에 섬광·방향선·Hit·숫자·SFX →
//   타격 정지 → 공격 자세 hold(처치는 실제 사망 확인 때만 길게) → 결과 유지 → Rig Home으로 복귀.
//   카메라 기준은 항상 world.BaseWorldPosition/Rotation/BaseFov(= CombatSceneRig Home). 숫자를 하드코딩하지 않는다.
//   MotionProfile/SetPosePaused는 애니 담당 계약 API를 리플렉션으로 찾는다(아직 없으면 null fallback, 컴파일 의존 없음).
public class CombatPresentationDirector : MonoBehaviour
{
    [Header("Snappy combat: quick preparation, authored contact pose, held impact")]
    public bool snappyCombat = true;
    [Range(0.18f, 0.65f)] public float attackPreparationSeconds = 0.28f;
    [Range(0f, 0.15f)] public float snappyRecoverySeconds = 0.04f;
    [Tooltip("Maximum actor approach during a closeup. Camera framing provides the enlargement; targets retain their slots.")]
    [Range(0f, 2.5f)] public float maxCloseupApproach = 1.2f;

    // 회귀 검사용: true면 모든 연출 생략·예약 없음·Busy 없음(=기존 즉시 동작과 동일).
    public static bool GlobalDisable;
    static readonly List<CombatPresentationDirector> active = new List<CombatPresentationDirector>();

    [Header("연결")]
    public CombatWorldView world;
    public BattleStageView stage;
    public HandManager hand;
    public BattleContext battle;
    public CardEffectResolver effects;
    public Image closeupDim;              // legacy: StageFull 위·World3DView 아래, raycast 끔. Scene 직접 출력에서는 3D 위 Canvas라 sceneDimAlpha 사용
    public RectTransform impactLayer;      // 임시 피해 숫자 부모(표찰 숨김과 무관)
    public TMPro.TMP_FontAsset impactFont;
    [Tooltip("대상 스포트라이트(같은 오브젝트에 있으면 자동 연결). 없으면 기존 동작 그대로")]
    public CombatSpotlightController spotlights;

    [Header("켜기")]
    public bool presentationEnabled = true;
    public bool impactCommitCards = true;  // 대표 직접 카드를 타격 시점 확정으로
    public bool enemyWindup = true;        // 몬스터 공격을 모션 타격 시점 확정으로
    public bool hidePlatesDuringCloseup = true;
    // 근거: WarriorCardEffects/MageCardEffects/ArcherCardEffects/ApplyCommon에서 선택 대상에 Hit(target)이 주 효과인 카드,
    // CardUpgradeRules.Damage 대상과 교차 확인. 광역(011·202·309·105 연계)·랜덤(010)·피해 없는 대상 카드(206~208·303·306·311·314)는 제외.
    // 사냥개·확산·앙코르·처형·반격 등 부가 피해는 commit 1회 안에서 기존 규칙대로 같이 처리된다(별도 재실행 없음).
    [Tooltip("타격 시점에 확정할 대상 지정 직접 공격 카드 ID")]
    public List<string> deferredCardIds = new List<string> {
        "001", "002", "003", "004", "005",          // 전사
        "101", "102", "105", "106", "109", "110",   // 마법사 (105는 비연계일 때만: NeedsTargetNow)
        "201", "203", "204", "205", "211",          // 궁수
        "304" };                                    // 공용 휘두르기

    // 광역·랜덤 카드: 예약 → 영향 대상군 순차 점등(시각) → 완료 후 기존 동시 효과 1회 확정 → 짧은 피격 표시.
    // 대상군 = battle.enemies 중 IsAvailable() (HitAll/Hit/011의 실제 피해 조건과 같다. 011 루프의 Health>0 뒤 Hit이 IsAvailable 재검증).
    // 105는 연계(NeedsTargetNow=false)일 때만. 010은 타격마다 기존 RandomTarget이 고르므로 '가능 대상군'(확정 아님) 표시 예외.
    [Header("광역·랜덤 카드 전조 (스포트라이트 필요)")]
    public bool groupCueCards = true;
    // 111(데우스: 이번 턴 재시전, 대상 RandomTarget)·315(불타는 손: 손패 소멸 후 RandomTarget 시전)는 2026-12-09 적용표에서 누락 발견 → 랜덤 후보군.
    public List<string> groupCueCardIds = new List<string> { "011", "202", "309", "105", "010", "111", "315" };
    [Tooltip("실제 대상을 미리 알 수 없는 랜덤 카드: 가능 대상군 조명(확정 대상 아님)")]
    public List<string> candidateCueCardIds = new List<string> { "010", "111", "315" };
    [Tooltip("직접 카드 클로즈업 전 대상 조명 전조를 기다린다")]
    public bool directCardCue = true;
    [Tooltip("몬스터 공격 windup 중 플레이어 조명(대기 없음)")]
    public bool enemyCue = true;

    [System.Serializable]
    public class JobAttackTiming
    {
        [Tooltip("Attack 클립(Take 001 전체) 재생 시작 초. 원본 초반은 대기 자세. 재생 속도는 바꾸지 않는다.")]
        public float attackStart = 0f;
        [Tooltip("공격 재생 시작 후 AttackImpact 이벤트가 없을 때 확정(타격) 시점 초.")]
        public float impactFallback = 0.65f;
        [Tooltip("타격 후 복귀(줌아웃) 시작까지 유지 초.")]
        public float returnAfterImpact = 0.25f;
        [Tooltip("[구버전] 2026-12-09부터 클로즈업은 meleeGap/rangedGap 압축을 쓴다. 값만 보존")]
        [Range(0, 0.9f)] public float lungeFraction = 0.5f;
    }

    // [미확정 테스트값] PM 접촉시트: 실제 공격 Warrior 약 5.74초, Mage/Archer 약 4.48~5.97초. PM 재검증 대상.
    [Header("직업별 공격 구간 [미확정 테스트값, 속도 압축 없음]")]
    public JobAttackTiming warriorTiming = new JobAttackTiming { attackStart = 5.1f, impactFallback = 0.65f };
    public JobAttackTiming mageTiming = new JobAttackTiming { attackStart = 4.0f, impactFallback = 0.65f, lungeFraction = 0.1f };
    public JobAttackTiming archerTiming = new JobAttackTiming { attackStart = 4.0f, impactFallback = 0.65f, lungeFraction = 0f };

    [Header("클로즈업 타이밍 (unscaled 초) [테스트값, 영상은 약3초 → 시험 약1초]")]
    public float zoomInTime = 0.12f;
    public float zoomOutTime = 0.2f;
    [Tooltip("연출 1회의 절대 상한(unscaled 초). 실제 마감 = 시작 + min(예상 길이 + timeoutMargin, 이 값)")]
    public float maxPresentationSeconds = 6f;
    [Tooltip("예상 길이에 더하는 여유(초). 이벤트 지연·프레임 저하 대비")]
    public float timeoutMargin = 1f;

    [Header("몬스터 공격 클립 [미확정 테스트값: 원본 1.67초, 모션 약 0.33초 부근, 압축 없음]")]
    public float monsterAttackStart = 0f;
    public float enemyImpactFallback = 0.33f;
    public float enemyActedWait = 1f;      // 타격 뒤 TurnManager의 Act 결과를 기다리는 상한

    [Header("클로즈업 구도 [테스트값]")]
    // 고정 midpoint+zoom 대신 공격자(시작·전진 위치)+대상 renderer bounds 합집합을 viewport 안전 범위에 맞춘다.
    [Tooltip("클로즈업에서 두 개체가 들어갈 viewport 범위(x .12~.88, y .20~.75). HUD/손패 영역 회피용.")]
    // 2026-12-09 PM: 높이 .38 → .52(몸 bounds 기준). 아래 손패 위·위쪽 HUD 아래. 무기는 두 배우 사이로 bounds 밖에 보일 수 있다.
    public Rect closeupSafeViewport = Rect.MinMaxRect(0.12f, 0.20f, 0.88f, 0.72f);
    [Range(0.3f, 1f)] public float closeupFovScale = 0.62f;   // PM 시험 .6~.65
    [Tooltip("bounds 여유(크기 비율). 공격 모션이 Idle bounds보다 커지는 것 대비(PM 시험 .08~.1)")]
    public float fitPadding = 0.09f;
    public float closeupExtraPitch = 0f;    // 기준 회전에 더하는 pitch(도)
    public float minCameraDistance = 1.0f;  // 가장 가까운 bounds 면까지 최소 거리(m)
    public Rect LastCloseupViewport { get; private set; } // 줌인 완료 시 합집합 bounds의 실제 viewport 범위(검증용)
    public bool LastCloseupFitted { get; private set; }
    public float minContactDistance = 1.2f;

    [Header("임팩트 [임시 강조, 완성 VFX 아님]")]
    public float hitStopSeconds = 0.05f;
    [Range(0.01f, 1f)] public float hitStopTimeScale = 0.1f;
    public float shakeAmount = 0.08f;
    public float shakeSeconds = 0.12f;
    public Color hitFlash = new Color(1f, 0.78f, 0.65f, 1f);
    public float hitFlashSeconds = 0.08f;
    [Range(0, 1)] public float dimAlpha = 0.55f;
    [Tooltip("Scene 직접 출력(world.SceneBased)일 때 closeupDim alpha. Canvas가 3D 화면 전체 위에 그려지므로 배우까지 어두워진다 → 기본 0(비대상 배우 dimTint만 사용)")]
    [Range(0, 1)] public float sceneDimAlpha = 0f;
    public Color dimTint = new Color(0.45f, 0.45f, 0.5f, 1f);   // PM .45: 비참여 배우
    public Color damageColor = new Color(1f, 0.3f, 0.25f, 1f);
    public float damageNumberSeconds = 1.1f;   // 결과 유지 끝까지 읽히게(마지막 20%만 페이드)
    [Tooltip("피해 숫자 기준점: Head/Foot 중간점에서 위로(m). 몸통 중앙 근처")]
    public float numberHeightOffset = 0.2f;
    [Tooltip("피해 숫자가 떠오르는 거리(ImpactLayer 단위). 위쪽 범위 제한에 포함")]
    public float numberFloat = 40f;
    [Tooltip("피해 숫자 상자 전체(떠오름 포함)가 머물 viewport 범위. 상단 HUD·하단 손패 회피")]
    // 상단 HUD 패널 아래 30px(720p 기준 y≈.66)까지만. 머리 위가 넘치면 공격 반대쪽 어깨 옆으로 옮긴다.
    public Rect numberSafeViewport = Rect.MinMaxRect(0.12f, 0.20f, 0.88f, 0.66f);

    [Header("짧은 표시 (광역·자동·추가타·몬스터)")]
    public float shortImpactDelay = 0.18f;
    public float shortDuration = 0.45f;
    public float shortLunge = 0.25f;
    public float multiHitInterval = 0.14f;
    public int maxVisualHits = 3;

    [Header("양방향 클로즈업 흐름 [시험값, PM 시험 범위]")]
    [Tooltip("명중 VFX/SFX·배경 dim 컴포넌트. 비우면 같은 오브젝트에서 찾거나 런타임에 추가(임시 절차 효과)")]
    public CombatImpactEffects impactEffects;
    [Tooltip("줌인 완료 후 공격 시작 전 카메라 정지(안정) 초")]
    public float stabilizeSeconds = 0.06f;
    [Tooltip("일반 명중 후 공격 자세 유지 초(PM 시험 .45~.6)")]
    public float poseHoldSeconds = 0.5f;
    [Tooltip("실제 사망 확인 때만 쓰는 자세 유지 초(PM 시험 .7~1)")]
    public float killHoldSeconds = 0.85f;
    [Tooltip("근접: 연출 오프셋 후 두 배우 발 기준 거리(m). 실제 슬롯/판정은 그대로")]
    public float meleeGap = 1.25f;
    [Tooltip("원거리: 압축 후 거리(m). 큰 빈 공간을 줄여 두 배우가 함께 크게 보이게")]
    public float rangedGap = 2.6f;
    [Tooltip("압축 거리 중 대상이 공격자 쪽으로 움직이는 비율(나머지는 공격자 전진)")]
    [Range(0, 0.5f)] public float targetCompressShare = 0.3f;
    [Tooltip("공격 중 접촉 순간까지 더 내딛는 거리(m, 근접)")]
    public float contactLunge = 0.2f;
    [Tooltip("[profile 없음 fallback 전용] 궁수/마법사 발사 후 비행 초. profile이 있으면 SafeLaunch→SafeImpact 또는 projectileFlightSecondsFallback")]
    public float projectileSeconds = 0.16f;
    [Tooltip("몬스터 공격 전 플레이어 조명 전조 초")]
    public float enemyCueSeconds = 0.12f;
    [Tooltip("몬스터 공격 자세 해제 후 결과 유지 초")]
    public float enemyResultHold = 0.15f;
    [Tooltip("배경 Renderer MPB dim 사용(Scene 기반). Canvas dim(sceneDimAlpha)은 대상까지 어둡게 하므로 0 유지")]
    public bool stageDim = true;
    [Tooltip("지원·방어·약화 카드 짧은 표시(발밑 고리). 공격 줌은 쓰지 않는다")]
    public bool supportPulses = true;
    public float impactShake = 0.05f;
    [Tooltip("대상 Hit 정점에서 hold(자세 정지). profile hitPeakSeconds가 없을 때의 정점 초")]
    public float hitPeakFallback = 0.1f;
    [Tooltip("[임시 procedural 반응] 원본 Hit 미확정(정지 fallback) 대상 — 플레이어·profile 없는 배우 — 을 공격 방향으로 짧게 밀었다 복귀(m, PM .08~.12). 0이면 끔. 원본 Hit 확정 후 제거 대상")]
    public float heroRecoil = 0.15f;   // P1 visual: .12~.18
    [Tooltip("몬스터 근접: 압축 후 두 몸 bounds 표면 사이 여유(m). 0 = 맞닿음. 실제 슬롯 불변")]
    public float monsterContactSlack = 0.02f;
    [Tooltip("줌 완료(안정 포함) → 접촉 목표 초. 공격 클립을 줌 시작과 함께 재생하고, 부족하면 준비 구간 앞부분을 건너뛴다(재생 속도·접촉 프레임 불변)")]
    public float contactAfterZoom = 0.5f;
    [Tooltip("분리 클립 앞부분을 건너뛰는 최대 초(PM/visual .25~.35). 접촉 프레임(예: 전사 f167=1.067s)은 그대로")]
    public float maxStartSkip = 0.35f;
    [Tooltip("피해 숫자 화면 크기(px, Canvas scaleFactor 보정)")]
    public float numberPixelSize = 44f;
    [Tooltip("Shot 동안 비참여 배우를 카메라 반대쪽(깊이 뒤)으로 미는 연출 오프셋(m, PM .3~.5). 슬롯 불변, RestoreAll에서 원복")]
    public float nonParticipantDepth = 0.4f;
    [Tooltip("피해 숫자: 몸 bounds 머리 위 간격(Canvas px)")]
    public float numberHeadGap = 30f;
    public float numberFontSize = 40f;   // [구버전] numberPixelSize 사용
    [Tooltip("명중 섬광 크기 = 대상 몸 높이 × 값(PM .3~.5)")]
    [Range(0.1f, 1f)] public float flashBodyRatio = 0.6f; // P2: 0.3→화면상 키의 15% → 0.6(보이는 크기 25~35% 목표)

    public bool IsBusy { get { return routine != null; } }
    public bool InCloseup { get; private set; }
    public bool HasPendingCard { get { return pending != null && !pending.committed; } }
    public bool WindupPending { get; private set; }
    public string LastPresentation { get; private set; } = "";
    public string LastCancelReason { get; private set; } = "";
    public string LastCommitResult { get; private set; } = "";
    public int PresentationCount { get; private set; }
    public int CommitCount { get; private set; }      // 예약 카드 확정 횟수(테스트)
    public int LastCommitManaDelta { get; private set; }
    public int LastReservedCost { get; private set; }
    // 몬스터 windup 진단: 타격 시점 이전에 플레이어 HP/방어가 바뀌면 위반(규칙이 모션보다 먼저 적용됨).
    public int EnemyWindupCount { get; private set; }
    public int WindupViolations { get; private set; }
    public string LastWindupLog { get; private set; } = "";
    float windupHpStart, windupBlockStart;

    class PendingCard
    {
        public CardView view;
        public CardDefinition card;
        public BattleMonster target;       // 직접 카드 주 대상(광역이면 null)
        public int targetLife;
        public CardTarget useTarget;       // UseCard로 들어온 원래 대상(광역의 사냥개 대상 등 기존 동작 보존)
        public List<BattleMonster> group;  // 광역/랜덤 전조 대상군(예약 시점)
        public List<int> groupLives;
        public bool committed;
    }
    PendingCard pending;
    int cueToken;                      // 현재 연출이 소유한 스포트라이트 큐(0=없음)
    public string LastCueResult { get; private set; } = "";
    bool committing;

    struct Snap { public CardTarget target; public int life; public float hp, block; }
    readonly List<Snap> snaps = new List<Snap>();
    float snapPlayerHp, snapPlayerBlock;
    int snapEnemyHits;
    bool hasSnapshot;

    // 몬스터 windup ↔ Act 결과 전달
    BattleMonster windupMonster;
    bool enemyActed;
    int actedHits;
    float actedPlayerLoss;
    bool actedPlayerHit;
    List<KeyValuePair<CombatActor3D, float>> actedOthers;

    Coroutine routine;
    float routineStarted;
    // 현재 연출의 강제 복구 시각(unscaled). TurnManager 대기 상한도 이 값을 따른다.
    public float BusyDeadline { get; private set; }
    public float LastDeadlineSeconds { get; private set; }
    bool lockedByMe, platesHiddenByMe, timeScaleChanged;
    float savedTimeScale = 1f, savedPlateAlpha = 1f;
    readonly List<GameObject> impactNumbers = new List<GameObject>();

    bool Enabled { get { return presentationEnabled && !GlobalDisable && isActiveAndEnabled && world != null && world.isActiveAndEnabled; } }

    void OnEnable()
    {
        if (!active.Contains(this)) active.Add(this);
        if (hand != null)
        {
            hand.CardUsing += OnCardUsing;
            hand.CardUsed += OnCardUsed;
            hand.ReserveCardUse = TryReserveCard;
            hand.CardUseHeld = CardInputHeld;
        }
        if (world != null) world.HoldDeathHide = () => InCloseup;
        if (spotlights == null) spotlights = GetComponent<CombatSpotlightController>();
        if (impactEffects == null) impactEffects = GetComponent<CombatImpactEffects>();
        if (impactEffects == null && Application.isPlaying) impactEffects = gameObject.AddComponent<CombatImpactEffects>(); // 임시: PM이 씬에 붙이면 그 설정 사용
        EnsureCardRouting();
        SetDim(0);
    }

    // 적용표(2026-12-09)의 필수 경로. 씬에 저장된 목록이 예전 값이어도 누락되지 않게 런타임에 합친다(제거는 하지 않음).
    public static readonly string[] RequiredDirectIds = { "001", "002", "003", "004", "005", "101", "102", "105", "106", "109", "110", "201", "203", "204", "205", "211", "304" };
    public static readonly string[] RequiredGroupIds = { "011", "202", "309", "105", "010", "111", "315" };
    public static readonly string[] RequiredCandidateIds = { "010", "111", "315" };

    public void EnsureCardRouting()
    {
        Union(deferredCardIds, RequiredDirectIds);
        Union(groupCueCardIds, RequiredGroupIds);
        Union(candidateCueCardIds, RequiredCandidateIds);
    }

    static void Union(List<string> list, string[] ids)
    {
        if (list == null) return;
        for (int i = 0; i < ids.Length; i++) if (!list.Contains(ids[i])) list.Add(ids[i]);
    }

    // PM 씬 적용 API(Editor에서 Undo/SetDirty 후 호출·저장): ImpactEffects 컴포넌트를 이 오브젝트에 붙여 연결하고 시험값 적용.
    // 카메라 Home(씬 BattleCamera Transform/FOV)·Rig·배치·UI는 읽지도 쓰지도 않는다.
    public string SetupDirectionScene()
    {
        if (impactEffects == null) impactEffects = GetComponent<CombatImpactEffects>();
        bool added = false;
        if (impactEffects == null) { impactEffects = gameObject.AddComponent<CombatImpactEffects>(); added = true; }
        return (added ? "ImpactEffects 추가·연결 | " : "ImpactEffects 연결 유지 | ") + ApplyRecommendedTuning();
    }

    // PM 적용 API(Editor에서 호출 후 씬 저장): 2026-12-09 PM 수용 시험값. 카메라 Home(씬 BattleCamera)은 절대 건드리지 않는다.
    public string ApplyRecommendedTuning()
    {
        fitPadding = 0.09f;
        closeupFovScale = 0.62f;
        closeupSafeViewport = Rect.MinMaxRect(0.12f, 0.20f, 0.88f, 0.72f);
        dimTint = new Color(0.45f, 0.45f, 0.5f, 1f);
        heroRecoil = 0.15f;
        monsterContactSlack = 0.02f;
        contactAfterZoom = 0.5f;
        maxStartSkip = 0.35f;
        numberPixelSize = 44f;
        flashBodyRatio = 0.6f;
        numberSafeViewport = Rect.MinMaxRect(0.12f, 0.20f, 0.88f, 0.66f);
        nonParticipantDepth = 0.4f;
        sceneDimAlpha = 0f;          // Canvas dim 금지(대상까지 어두워짐). 배경은 Renderer MPB dim
        stageDim = true;
        poseHoldSeconds = 0.5f;
        killHoldSeconds = 0.85f;
        damageNumberSeconds = Mathf.Max(damageNumberSeconds, 1.1f);
        zoomInTime = 0.15f;
        zoomOutTime = 0.22f;
        stabilizeSeconds = 0.06f;
        hitStopSeconds = 0.05f;
        EnsureCardRouting();
        string budget = ApplyBudget();
        return "OK tuning: fitPadding .09, fovScale .62, sceneDimAlpha 0, hold .5/kill .85, number " + damageNumberSeconds.ToString("0.00") +
            "s | " + budget + " | " + TimingReport();
    }

    // 가장 긴 연출(카드 단일·그룹·몬스터, 처치 hold 기준) + timeoutMargin + 0.5s를 넣을 수 있게 상한을 올린다(내리지 않음).
    // 씬 저장값(예: Director 3s / TurnManager 4s)은 Source 기본값을 바꿔도 그대로이므로 이 API로 갱신한다.
    public float RequiredPresentationSeconds()
    {
        CombatActor3D player = world != null ? world.PlayerActor() : null;
        float card = player != null ? CloseupSecondsFor(player)
            : Mathf.Max(CloseupSeconds(warriorTiming), Mathf.Max(CloseupSeconds(mageTiming), CloseupSeconds(archerTiming)) + projectileSeconds);
        int maxGroup = battle != null ? Mathf.Max(3, battle.enemies.Count) : 3;
        float group = PrecastSeconds(maxGroup) + card + Mathf.Max(0, maxVisualHits - 1) * multiHitInterval;
        float direct = PrecastSeconds(1) + card;
        return Mathf.Max(Mathf.Max(direct, group), EnemySeconds());
    }

    // PM 검사용: 실제 배우별 profile/fallback 접촉과 예상 길이·상한 적합 여부. "초과"가 없으면 안전.
    public string ActualTimingReport()
    {
        System.Text.StringBuilder b = new System.Text.StringBuilder();
        b.Append("상한 ").Append(maxPresentationSeconds.ToString("0.0")).Append("s, 여유 ").Append(timeoutMargin).Append("s | ");
        if (world != null)
            world.ForEachActor(a =>
            {
                if (a == null) return;
                float sec = a.IsPlayer ? CloseupSecondsFor(a) + PrecastSeconds(1) : EnemySecondsFor(a);
                b.Append(a.name).Append(": ").Append(MotionReport(a)).Append(" → ").Append(sec.ToString("0.00"))
                    .Append(FitsBudget(sec) ? "s OK | " : "s 초과 | ");
            });
        b.Append("필요 ").Append(RequiredPresentationSeconds().ToString("0.00")).Append("s");
        TurnManager[] managers = FindObjectsByType<TurnManager>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < managers.Length; i++)
            if (managers[i].presentation == this) b.Append(" | TurnManager 대기 ").Append(managers[i].presentationWaitLimit.ToString("0.0")).Append("s");
        return b.ToString();
    }

    public string ApplyBudget()
    {
        float need = RequiredPresentationSeconds() + Mathf.Max(0, timeoutMargin) + 0.5f;
        maxPresentationSeconds = Mathf.Max(maxPresentationSeconds, Mathf.Ceil(need * 2f) / 2f);
        string tm = "TurnManager 없음";
        TurnManager[] managers = FindObjectsByType<TurnManager>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < managers.Length; i++)
        {
            if (managers[i].presentation != this) continue;
            managers[i].presentationWaitLimit = Mathf.Max(managers[i].presentationWaitLimit, maxPresentationSeconds + 0.5f);
            tm = "TurnManager.presentationWaitLimit " + managers[i].presentationWaitLimit.ToString("0.0") + "s";
        }
        return "필요 " + RequiredPresentationSeconds().ToString("0.00") + "s, maxPresentationSeconds " + maxPresentationSeconds.ToString("0.0") + "s, " + tm;
    }

    void OnDisable()
    {
        if (hand != null)
        {
            hand.CardUsing -= OnCardUsing;
            hand.CardUsed -= OnCardUsed;
            if (hand.ReserveCardUse == (System.Func<CardView, CardDefinition, CardTarget, bool>)TryReserveCard) hand.ReserveCardUse = null;
            if (hand.CardUseHeld == (System.Func<bool>)CardInputHeld) hand.CardUseHeld = null;
        }
        CancelPresentation("비활성");
        active.Remove(this);
    }

    void Update()
    {
        // 전투 카메라가 처음 켜졌을 때 1회 효과 warmup(작은 투명 효과 .25s). 전역 셰이더 warmup은 하지 않는다.
        if (impactEffects != null && !impactEffects.Prewarmed && world != null && world.isActiveAndEnabled && world.Camera != null && world.Camera.isActiveAndEnabled)
        {
            impactEffects.Setup(world.Camera, EffectLayer());
            impactEffects.Prewarm(world.Camera.transform.position + world.Camera.transform.forward * 8f);
        }
        if (!numbersWarmed && world != null && world.isActiveAndEnabled && world.Camera != null && world.Camera.isActiveAndEnabled) WarmNumbers();
        if (routine != null && Time.unscaledTime > BusyDeadline)
            CancelPresentation("타임아웃");
        if (world != null && !InCloseup) world.SetOutsideTints();
    }

    // ── 비상/외부 취소 ──
    public static void CancelAll()
    {
        for (int i = active.Count - 1; i >= 0; i--) if (active[i] != null) active[i].CancelPresentation("CancelAll");
    }

    public void CancelPresentation(string reason)
    {
        bool hadSomething = routine != null || pending != null || cueToken != 0 || lockedByMe || platesHiddenByMe || timeScaleChanged || InCloseup || WindupPending || paused.Count > 0;
        if (routine != null) { StopCoroutine(routine); routine = null; }
        RestoreAll(true); // 취소·중단·timeout·전투 종료: 강제 Idle
        if (hadSomething) LastCancelReason = reason;
    }

    // forceIdle=false: 연출 본문이 끝까지 정상 완료 → 위치·색·조명·카메라만 복구하고 Attack 잔여 회수·Idle 복귀 타이머는 Actor가 이어 간다.
    // forceIdle=true : 취소·중단(대상 소멸 등 본문 조기 종료)·timeout → 즉시 Idle.
    void RestoreAll(bool forceIdle)
    {
        if (effects != null)
        {
            effects.archerEffects.deferStrikes = false;
            if(activeHoundStrike!=null){effects.archerEffects.ResolveStrike(effects,activeHoundStrike);activeHoundStrike=null;}
            while (effects.archerEffects.pendingStrikes.Count > 0)
                effects.archerEffects.ResolveStrike(effects, effects.archerEffects.pendingStrikes.Dequeue());
        }
        var dogView = world != null ? world.GetComponent<HoundCompanionView>() : null;
        if (dogView != null) dogView.RestorePose();
        // 미확정 예약: 카드·비용 그대로, 숨긴 카드만 다시 보이게. 확정된 예약은 롤백하지 않는다.
        if (pending != null && !pending.committed && hand != null) hand.RestoreReservedCard(pending.view);
        pending = null;
        if (cueToken != 0 && spotlights != null) spotlights.EndCue(cueToken);
        cueToken = 0;
        committing = false;
        WindupPending = false;
        windupMonster = null;
        enemyActed = false;
        InCloseup = false;
        RestoreTimeScale();
        ReleaseAllPoses();
        shotHits.Clear();
        if (impactEffects != null) impactEffects.ClearAll(); // 남은 섬광·발사체·배경 MPB dim 복구
        if (world != null)
        {
            world.ResetCamera();
            world.ForEachActor(a => a.ResetPresentation(forceIdle || snappyCombat));
        }
        SetDim(0);
        if (platesHiddenByMe && stage != null && stage.plateGroup != null) stage.plateGroup.alpha = stage.HudVisible ? savedPlateAlpha : 0f;
        platesHiddenByMe = false;
        if (lockedByMe && stage != null) stage.SetPresentationLock(false);
        lockedByMe = false;
        if (forceIdle)
        {
            var numbers = new List<GameObject>(impactNumbers);
            for (int i = 0; i < numbers.Count; i++) DisposeNumber(numbers[i]);
        }
        impactNumbers.Clear();
    }

    // ── 스냅샷 ──
    void TakeSnapshot()
    {
        snaps.Clear();
        hasSnapshot = battle != null;
        if (!hasSnapshot) return;
        for (int i = 0; i < battle.enemies.Count; i++)
        {
            BattleMonster m = battle.enemies[i] as BattleMonster;
            if (m == null) continue;
            snaps.Add(new Snap { target = m, life = m.life, hp = m.health, block = m.block });
        }
        snapPlayerHp = battle.Health;
        snapPlayerBlock = battle.Block;
        snapEnemyHits = effects != null ? effects.EnemyHitCalls : 0;
    }

    List<KeyValuePair<CardTarget, float>> DamagedEnemies()
    {
        var list = new List<KeyValuePair<CardTarget, float>>();
        for (int i = 0; i < snaps.Count; i++)
        {
            BattleMonster m = snaps[i].target as BattleMonster;
            if (m == null || m.life != snaps[i].life) continue;
            float hpLoss = snaps[i].hp - m.health;
            float blockLoss = snaps[i].block - m.block;
            if (hpLoss > 0.001f || blockLoss > 0.001f) list.Add(new KeyValuePair<CardTarget, float>(m, Mathf.Max(0, hpLoss)));
        }
        return list;
    }

    List<KeyValuePair<CombatActor3D, float>> ToActors(List<KeyValuePair<CardTarget, float>> damaged, CardTarget exclude)
    {
        var list = new List<KeyValuePair<CombatActor3D, float>>();
        for (int i = 0; i < damaged.Count; i++)
        {
            if (damaged[i].Key == exclude) continue;
            CombatActor3D a = world.FindActor(damaged[i].Key);
            if (a != null) list.Add(new KeyValuePair<CombatActor3D, float>(a, damaged[i].Value));
        }
        return list;
    }

    // HUD 구독과 별개로 손패 자체 입력 게이트: 예약·클로즈업·windup 중 카드 사용/드래그/턴 종료 버튼 차단.
    // HandManager.RulesAllowCardUse(확정·턴 종료 요청 경로)에는 영향 없음.
    public bool CardInputHeld() { return pending != null || InCloseup || WindupPending; }

    // ── 카드: 예약(impact-commit) ──
    bool TryReserveCard(CardView view, CardDefinition card, CardTarget target)
    {
        if (!Enabled || !impactCommitCards || card == null || effects == null) return false;
        if (pending != null || InCloseup || WindupPending) return false; // 예약/클로즈업 중에는 받지 않는다(입력도 잠김)
        if (!deferredCardIds.Contains(card.cardId) || !effects.NeedsTargetNow(card)) return TryReserveGroup(view, card, target);
        CardTarget resolved = target != null ? target : (battle != null ? battle.SelectedTarget : null);
        BattleMonster m = resolved as BattleMonster;
        if (m == null || !m.IsAvailable()) return false;
        CombatActor3D attacker = world.PlayerActor();
        CombatActor3D victim = world.FindActor(m);
        if (attacker == null || victim == null) return false; // 3D 개체 없음 → 기존 즉시 처리
        // 타이밍 값이 마감 상한을 넘으면 확정 전에 타임아웃되어 카드가 조용히 돌아오므로 예약하지 않는다(기존 즉시 처리 + 경고).
        float closeup = CloseupSecondsFor(attacker);
        if (!FitsBudget(closeup))
        {
            Debug.LogWarning("[Combat3D] 클로즈업 예상 " + closeup.ToString("0.00") + "초 + 여유가 상한 " + maxPresentationSeconds + "초 초과 → 예약 안 함(즉시 처리). " + TimingReport());
            return false;
        }
        // 대상 조명 전조: 예산에 들어갈 때만 기다린다. 넘으면 대기 0(조명은 동시에 켜지고 기존 클로즈업 계약 그대로).
        float precast = directCardCue ? PrecastSeconds(1) : 0f;
        float planned = precast;
        if (precast > 0 && !FitsBudget(closeup + precast))
        {
            Debug.LogWarning("[Combat3D] 대상 조명 전조 " + precast.ToString("0.00") + "초를 넣으면 상한 초과 → 전조 대기 생략. " + TimingReport());
            precast = 0f;
        }
        if (routine != null) CancelPresentation("다음 카드"); // 이전 짧은 표시만 정리(규칙 영향 없음)
        pending = new PendingCard { view = view, card = card, target = m, targetLife = m.life, useTarget = m };
        LastReservedCost = effects.GetCost(card);
        hand.SetCardVisible(view, false);
        cueToken = directCardCue && spotlights != null ? spotlights.BeginCue(new List<CardTarget> { m }, CombatSpotlightController.CueKind.Attack) : 0;
        if (cueToken == 0) precast = 0f;
        MarkReserve(precast, planned > 0 && precast <= 0 && cueToken != 0);
        LastCueResult = cueToken != 0 ? "직접 전조 " + precast.ToString("0.00") + "s" : "직접 전조 없음(조명 없음)";
        Begin(WithCue(precast, victim, CardCloseup(attacker, victim)), "카드 타격 확정 " + card.cardId, closeup + precast);
        return true;
    }

    // 광역·연계 광역·랜덤 카드 예약. 스포트라이트가 없거나 3D 개체가 없거나 예산을 넘으면 false → 기존 즉시 처리.
    bool TryReserveGroup(CardView view, CardDefinition card, CardTarget useTarget)
    {
        if (!groupCueCards || spotlights == null || !spotlights.isActiveAndEnabled || battle == null) return false;
        if (!groupCueCardIds.Contains(card.cardId) || effects.NeedsTargetNow(card)) return false; // 105 비연계 등 대상 카드는 여기 아님
        List<CardTarget> targets = new List<CardTarget>();
        List<BattleMonster> group = new List<BattleMonster>();
        List<int> lives = new List<int>();
        for (int i = 0; i < battle.enemies.Count; i++)
        {
            BattleMonster e = battle.enemies[i] as BattleMonster;
            if (e == null || !e.IsAvailable()) continue; // 실제 효과(Hit)의 IsAvailable 조건과 동일하게 제외
            targets.Add(e); group.Add(e); lives.Add(e.life);
        }
        if (group.Count == 0) return false;
        float precast = PrecastSeconds(group.Count);
        CombatActor3D groupPlayer = world.PlayerActor();
        float expected = precast + (groupPlayer != null ? CloseupSecondsFor(groupPlayer) : CloseupSeconds(warriorTiming))
            + Mathf.Max(0, maxVisualHits - 1) * multiHitInterval;
        if (!FitsBudget(expected))
        {
            Debug.LogWarning("[Combat3D] 광역 전조+표시 예상 " + expected.ToString("0.00") + "초 + 여유가 상한 초과 → 예약 안 함(즉시 처리). " + TimingReport());
            return false;
        }
        if (routine != null) CancelPresentation("다음 카드");
        bool candidates = candidateCueCardIds.Contains(card.cardId);
        int token = spotlights.BeginCue(targets, candidates ? CombatSpotlightController.CueKind.Candidates : CombatSpotlightController.CueKind.Attack);
        if (token == 0) return false; // 조명할 3D 개체 없음 → 기존 즉시 처리
        cueToken = token;
        pending = new PendingCard { view = view, card = card, target = null, useTarget = useTarget, group = group, groupLives = lives };
        LastReservedCost = effects.GetCost(card);
        hand.SetCardVisible(view, false);
        MarkReserve(precast, false);
        LastCueResult = (candidates ? "가능 대상군(확정 아님) " : "광역 대상 ") + group.Count + " 전조 " + precast.ToString("0.00") + "s";
        Begin(GroupCast(precast, card), "광역 전조 확정 " + card.cardId, expected);
        return true;
    }

    float PrecastSeconds(int count)
    {
        return spotlights != null && spotlights.isActiveAndEnabled && spotlights.attackCues ? spotlights.CueSeconds(count) : 0f;
    }

    // 직접 카드: 대상 조명 점등 완료까지(최대 maxWait) 기다린 뒤 기존 클로즈업. 대기 중 대상이 사라지면 미확정 취소.
    IEnumerator WithCue(float maxWait, CombatActor3D victim, IEnumerator body)
    {
        if (maxWait > 0f && cueToken != 0)
        {
            Lock();
            float limit = Time.unscaledTime + maxWait + 0.1f;
            while (!CueActuallyReady() && Time.unscaledTime < limit)
            {
                if (!world.IsAlive(victim)) { LastCommitResult = "취소: 전조 중 대상 소멸"; yield break; }
                if (CueBlocked()) { LastCommitResult = "취소: 전조 중 커튼/조명 중단"; yield break; }
                yield return null;
            }
            // timeout을 준비 완료로 보지 않는다: 실제로 준비되지 않았으면 미확정 취소(카드·비용 그대로, RestoreAll이 복구).
            if (!CueActuallyReady()) { LastCommitResult = "취소: 전조 준비 timeout"; yield break; }
        }
        MarkCueReady();
        yield return body;
    }

    // 광역: 순차 점등 완료 → 공격 모션(접촉 직전 구간) → 접촉 시점 기존 동시 효과 1회 확정 → 실제 피해 대상 피격 → 복귀.
    // 효과 본문(011 루프·HitAll·309 소멸·010 RandomTarget)은 CommitReservedCard 안에서 원본 그대로 한 번만 돈다.
    IEnumerator GroupCast(float maxWait, CardDefinition card)
    {
        Lock();
        float limit = Time.unscaledTime + maxWait + 0.1f;
        while (!CueActuallyReady() && Time.unscaledTime < limit)
        {
            if (!GroupIntact()) { LastCommitResult = "취소: 전조 중 대상군 변경"; yield break; }
            if (CueBlocked()) { LastCommitResult = "취소: 전조 중 커튼/조명 중단"; yield break; }
            yield return null;
        }
        if (!CueActuallyReady()) { LastCommitResult = "취소: 전조 준비 timeout"; yield break; } // timeout ≠ 준비 완료
        MarkCueReady();

        // 그룹/후보군 클로즈업: 플레이어 + 예고 대상군 전체를 실제 카메라로 확대(대상마다 줌 반복 없음).
        // 랜덤 후보군(010·111·315)은 '가능 대상군'만 함께 비추고, 실제 명중 표시는 확정(RNG 실행) 뒤 실제 피해 대상에만.
        bool attackCard = card.cardCategory == "Attack" || CardEffectResolver.IsSpell(card);
        CombatActor3D player = world.PlayerActor();
        List<CombatActor3D> framed = new List<CombatActor3D>();
        for (int i = 0; i < pending.group.Count; i++)
        {
            CombatActor3D a = world.FindActor(pending.group[i]);
            if (a != null) framed.Add(a);
        }
        bool candidates = candidateCueCardIds.Contains(card.cardId);
        Shot s = player != null && framed.Count > 0 ? PrepareShot(player, null, framed, false) : null;
        Motion m = player != null ? MotionFor(player, card) : default(Motion);
        float skip = s != null ? LeadSkip(m) : 0f;
        int events = player != null ? player.ImpactEventCount : 0;
        // 공격 클립은 줌인과 함께 시작(조명 전조 완료 뒤). 접촉 프레임·재생 속도는 그대로.
        if (attackCard && player != null) player.PlayAttack(m.start + skip, m.rate);
        float t0 = Time.unscaledTime;
        MarkAttackStart();
        if (s != null)
        {
            yield return ZoomIn(s, () => GroupIntact());
            if (s.aborted) { LastCommitResult = "취소: 줌인 중 대상군 변경"; yield break; }
        }
        bool launched = false, groupSwung = false;
        bool volley = attackCard && player != null && m.projectile && framed.Count > 0;
        float contactAt = m.contact - skip, releaseAt = m.release - skip;
        for (float t = Time.unscaledTime - t0; t < contactAt; t = Time.unscaledTime - t0)
        {
            if (!GroupIntact()) { LastCommitResult = "취소: 공격 중 대상군 변경"; yield break; }
            if (!snappyCombat && attackCard && player != null && !m.ranged && player.ImpactEventCount != events) break;
            if (attackCard && player != null && !groupSwung && t >= (m.ranged ? releaseAt : contactAt - 0.12f)) { groupSwung = true; AttackSfx(player, !m.ranged); }
            if (volley && !launched && t >= releaseAt)
            {
                launched = true;
                LaunchVolley(player, framed, Mathf.Max(0.02f, contactAt - t), candidates);
            }
            if (s != null && attackCard && !m.ranged) player.Offset = s.attackerMove + s.dir * contactLunge * Smooth(t / Mathf.Max(0.01f, contactAt));
            yield return null;
        }
        // 줌이 길어 발사 시각을 이미 지났으면: 확정 전에 최소 비행을 보장(발사 → 도달 → 확정 순서 유지)
        if (volley && !launched)
        {
            launched = true;
            LaunchVolley(player, framed, minProjectileFlight, candidates);
            yield return Wait(minProjectileFlight);
            if (!GroupIntact()) { LastCommitResult = "취소: 비행 중 대상군 변경"; yield break; }
        }

        if (attackCard && player != null && !groupSwung) { groupSwung = true; AttackSfx(player, !m.ranged); }
        if (!CommitPending()) yield break; // 접촉 시점 1회(효과 본문·RNG는 원본 그대로 한 번)
        var hit = HitList(DamagedEnemies(), null);
        int shown = 0;
        for (int i = 0; i < hit.Count; i++)
        {
            if (hit[i].actor == player) continue;
            // 후보군(랜덤 다단)은 실제 피해 대상만 순서대로 짧은 박자. 광역은 동시에.
            if (candidates && shown > 0 && shown < maxVisualHits) yield return Wait(multiHitInterval);
            ImpactVisual(attackCard ? player : null, hit[i].actor, hit[i].damage, true, !m.ranged, hit[i].killed, false);
            shown++;
        }
        for (int i = 0; i < hit.Count; i++) if (hit[i].actor == player) ImpactVisual(null, player, hit[i].damage, true, false, false, false);
        if (shown > 0) yield return HitStop();
        bool anyKill = false;
        for (int i = 0; i < hit.Count; i++) anyKill |= hit[i].killed;
        yield return Hold(s, attackCard ? player : null, null, anyKill);
        yield return Wait(player != null ? Timing(player).returnAfterImpact : 0.2f);
        if (s != null) yield return ZoomOut(s);
        bodyCompleted = true;
    }

    // ── 시간 순서 기록(PM 실측용, unscaled 초, 예약 시각 기준 상대값) ──
    public float LastReserveTime { get; private set; } = -1;
    public float LastCueReadyAt { get; private set; } = -1;
    public float LastAttackStartAt { get; private set; } = -1;
    public float LastCommitAt { get; private set; } = -1;
    public float LastPlannedPrecast { get; private set; }
    public bool LastPrecastSkipped { get; private set; }   // 예산 초과 fallback으로 전조 대기를 생략했는지
    public int PrecastSkipCount { get; private set; }
    public string LastTimeline { get; private set; } = "";

    void MarkReserve(float plannedPrecast, bool skipped)
    {
        LastReserveTime = Time.unscaledTime;
        LastCueReadyAt = LastAttackStartAt = LastCommitAt = -1;
        LastPlannedPrecast = plannedPrecast;
        LastPrecastSkipped = skipped;
        if (skipped) PrecastSkipCount++;
        LastTimeline = "예약 0.000" + (skipped ? " [전조 대기 생략: 예산 초과]" : "");
    }
    float Since() { return Time.unscaledTime - LastReserveTime; }
    void MarkCueReady() { if (LastCueReadyAt < 0) { LastCueReadyAt = Since(); LastTimeline += " → CueReady " + LastCueReadyAt.ToString("0.000"); } }
    void MarkAttackStart() { if (LastAttackStartAt < 0) { LastAttackStartAt = Since(); LastTimeline += " → AttackStart " + LastAttackStartAt.ToString("0.000"); } }
    void MarkCommit() { LastCommitAt = Since(); LastTimeline += " → Commit " + LastCommitAt.ToString("0.000"); }

    // 순서 검증: 예약 < CueReady ≤ AttackStart < Commit. 전조가 실제로 있었어야 한다(조명 없음·예산 생략·0초 전조는 FAIL).
    public string CheckTimelineOrder()
    {
        string why = "";
        if (LastPrecastSkipped) why = "전조 대기 생략(예산 fallback)";
        else if (LastPlannedPrecast <= 0f) why = "전조 없음(조명 큐 미시작: " + LastCueResult + ")";
        else if (LastCueReadyAt <= 0f || LastCueReadyAt < LastPlannedPrecast - 0.05f) why = "전조 완료가 계획보다 이름";
        else if (LastAttackStartAt < LastCueReadyAt - 0.0001f) why = "공격이 전조 완료보다 먼저";
        else if (LastCommitAt <= LastAttackStartAt) why = "확정이 공격 시작보다 먼저/없음";
        return (why.Length == 0 ? "PASS " : "FAIL " + why + " | ") + LastTimeline + " (계획 전조 " + LastPlannedPrecast.ToString("0.000") + ")";
    }

    // 실제 준비 완료: 큐가 살아 있고(조명 컴포넌트 활성·큐 존재), 커튼 전환 중이 아니며, 순차 점등 시간이 지났다.
    // CueReady 단독은 "큐 없음/전환 중"에도 true라 대기 해제용일 뿐 준비 완료 근거로 쓰지 않는다.
    bool CueActuallyReady()
    {
        return cueToken != 0 && !CueBlocked() && spotlights.CueReady(cueToken);
    }

    // 전조를 계속할 수 없는 상태: 조명 비활성·큐 소실(Director 외부 EndAllCues/OnDisable)·커튼 전환 중.
    // Director는 동시에 큐를 하나만 가지므로 ActiveCueCount > 0 이면 자기 큐다.
    bool CueBlocked()
    {
        return spotlights == null || !spotlights.isActiveAndEnabled || spotlights.ActiveCueCount == 0 || CurtainTransition.IsBusyAny;
    }

    bool GroupIntact()
    {
        if (pending == null || pending.group == null) return true;
        for (int i = 0; i < pending.group.Count; i++)
        {
            BattleMonster g = pending.group[i];
            if (g == null || g.life != pending.groupLives[i] || !g.IsAvailable()) return false;
        }
        return true;
    }

    void Lock()
    {
        if (stage != null && !stage.PresentationLocked) { stage.SetPresentationLock(true); lockedByMe = true; }
    }

    // 타격 시점 1회 확정. AnimationEvent와 타이머가 둘 다 와도 once-guard로 한 번만.
    bool CommitPending()
    {
        if (pending == null || pending.committed) return false;
        pending.committed = true; // 재진입·중복 이벤트 차단(실패해도 다시 시도하지 않음)
        BattleMonster m = pending.target;
        bool isGroup = pending.group != null;
        bool valid = isGroup
            ? GroupIntact() && !effects.NeedsTargetNow(pending.card) // 예고한 대상군·연계 상태가 그대로일 때만
            : m != null && m.life == pending.targetLife && m.IsAvailable();
        if (!valid)
        {
            pending.committed = false; // 미확정으로 취소 → RestoreAll이 카드 복구
            LastCommitResult = isGroup ? "취소: 대상군/연계 변경" : "취소: 대상 생애 변경/사용 불가";
            return false;
        }
        int manaBefore = battle != null ? battle.Mana : 0;
        TakeSnapshot();
        committing = true;
        bool ok;
        effects.archerEffects.deferStrikes = true;
        try { ok = hand.CommitReservedCard(pending.view, pending.card, isGroup ? pending.useTarget : m); }
        finally { effects.archerEffects.deferStrikes = false; }
        committing = false;
        if (!ok)
        {
            pending.committed = false;
            LastCommitResult = "취소: 확정 시 규칙 재검사 실패";
            return false;
        }
        CommitCount++;
        MarkCommit();
        LastCommitManaDelta = manaBefore - (battle != null ? battle.Mana : 0);
        LastCommitResult = "확정 " + pending.card.cardId;
        return true;
    }

    // 확정 중 HandManager 이벤트: 재귀 연출 시작 금지. 그 밖의 즉시 카드만 짧은 표시.
    void OnCardUsing(CardDefinition card, CardTarget target)
    {
        if (committing || !Enabled) return;
        if (routine != null) CancelPresentation("다음 카드");
        TakeSnapshot();
    }

    void OnCardUsed(CardDefinition card, CardTarget target)
    {
        if (committing || !Enabled || !hasSnapshot) return;
        hasSnapshot = false;
        var damaged = DamagedEnemies();
        if (damaged.Count == 0) { SupportPulse(effects != null && effects.NeedsTarget(card, false) ? target : null); return; }
        // 공격/주문 카드만 플레이어 공격 모션. 그 밖(소품·패시브·보조 효과로 생긴 피해)은 피격 표시만.
        bool attackCard = card.cardCategory == "Attack" || CardEffectResolver.IsSpell(card);
        Begin(ShortHits(attackCard ? world.PlayerActor() : null, ToActors(damaged, null), 1), "카드 짧은 표시 " + card.cardId);
    }

    // 피해 없는 즉시 카드: 실제 결과(방어 증가·회복·대상 지정 약화)에 맞는 짧은 발밑 표시. 카메라·입력 잠금 없음, 규칙 값 읽기만.
    void SupportPulse(CardTarget target)
    {
        if (!supportPulses || impactEffects == null || battle == null) return;
        impactEffects.Setup(world.Camera, EffectLayer());
        CombatActor3D player = world.PlayerActor();
        CombatActor3D victim = target != null ? world.FindActor(target) : null;
        if (victim != null) { impactEffects.Pulse(victim.FootAnchor != null ? victim.FootAnchor.position : victim.transform.position, Radius(victim), CombatImpactEffects.Kind.Debuff); return; }
        if (player == null) return;
        Vector3 foot = player.FootAnchor != null ? player.FootAnchor.position : player.transform.position;
        if (battle.Block > snapPlayerBlock + 0.001f) impactEffects.Pulse(foot, Radius(player), CombatImpactEffects.Kind.Guard);
        else impactEffects.Pulse(foot, Radius(player), CombatImpactEffects.Kind.Support);
    }

    // ── 몬스터 ──
    // 다음 행동이 공격이면 공격 모션을 시작하고 true. TurnManager는 WindupPending이 풀리면 Act()를 한 번 부른다.
    bool enemyTrapBlocked;

    public bool BeginEnemyWindup(BattleMonster monster)
    {
        if (!Enabled || !enemyWindup || monster == null || !IsAttackAction(monster)) return false;
        if (monster.trap && !monster.spellAttack) return false;
        CombatActor3D attacker = world.FindActor(monster);
        CombatActor3D player = world.PlayerActor();
        if (attacker == null || player == null) return false;
        if (!FitsBudget(EnemySecondsFor(attacker))) { Debug.LogWarning("[Combat3D] 몬스터 windup 예상 길이 초과 → windup 생략. " + TimingReport()); return false; }
        if (routine != null) CancelPresentation("다음 몬스터");
        windupMonster = monster;
        windupHpStart = battle.Health; windupBlockStart = battle.Block;
        EnemyWindupCount++;
        LastWindupLog = monster.monsterName + " windup 시작 HP " + windupHpStart + "/방어 " + windupBlockStart;
        WindupPending = true;
        enemyActed = false;
        // 플레이어 조명: 대기 없이 동시 점등(몬스터 공격 타이밍·예산 불변). 다단 타격마다 반복하지 않는다.
        cueToken = enemyCue && spotlights != null ? spotlights.BeginCue(null, CombatSpotlightController.CueKind.EnemyAttack, true) : 0;
        // 협공(짝손이): 실제 행동 주체는 monster 하나(Act 1회). 상대 짝손이는 같은 컷에 함께 잡고 시각 공격 모션만 맞춘다.
        List<CombatActor3D> co = new List<CombatActor3D>();
        if (monster.NextActionCaption().Contains("협공") && monster.partner != null && monster.partner.IsAvailable())
        {
            CombatActor3D p = world.FindActor(monster.partner);
            if (p != null && p != attacker) co.Add(p);
        }
        Begin(EnemyCloseup(attacker, player, co), "몬스터 클로즈업 " + monster.monsterName + (co.Count > 0 ? " 협공" : ""), EnemySecondsFor(attacker));
        return true;
    }

    // 표시 분류만 읽는다(BattleMonster.NextActionCaption). 지원·준비·방어·예고·불가·무산은 공격 아님.
    public static bool IsAttackAction(BattleMonster m)
    {
        string c = m.NextActionCaption();
        if (c.Contains("불가") || c.Contains("무산") || c.Contains("없음") || c.Contains("준비") || c.Contains("방어") || c.Contains("예고") || c.Contains("지원") || c.Contains("소환"))
            return false;
        return c.Contains("공격") || c.Contains("협공");
    }

    public void NotifyEnemyActing(BattleMonster monster)
    {
        enemyTrapBlocked = monster != null && monster.trap && !monster.spellAttack;
        if (!Enabled) { hasSnapshot = false; return; }
        if (routine != null && windupMonster != monster) CancelPresentation("다음 몬스터");
        TakeSnapshot();
    }

    public void NotifyEnemyActed(BattleMonster monster)
    {
        if (!Enabled || !hasSnapshot) return;
        hasSnapshot = false;
        int hits = effects != null ? effects.EnemyHitCalls - snapEnemyHits : 0;
        float playerLoss = Mathf.Max(0, snapPlayerHp - battle.Health);
        bool playerHit = playerLoss > 0.001f || snapPlayerBlock - battle.Block > 0.001f;
        var others = ToActors(DamagedEnemies(), null); // 반격·반사·덫·DOT

        if (routine != null && windupMonster == monster)
        {
            // windup 진행 중인 공격: 결과만 넘기고 그 연출이 피격을 보여준다.
            actedHits = hits; actedPlayerLoss = playerLoss; actedPlayerHit = playerHit; actedOthers = others;
            LastWindupLog += " → Act 후 HP " + battle.Health + ", 타격 " + hits + "회";
            enemyActed = true;
            return;
        }
        CombatActor3D attacker = world.FindActor(monster);
        CombatActor3D player = world.PlayerActor();
        if (hits > 0 && attacker != null)
        {
            if (player != null && playerHit) others.Insert(0, new KeyValuePair<CombatActor3D, float>(player, playerLoss));
            if (enemyTrapBlocked && player != null && !playerHit) SpawnNumber(player,0);
            Begin(ShortHits(enemyTrapBlocked ? null : attacker, others, hits), "몬스터 공격(즉시) " + hits + "타");
        }
        else if (others.Count > 0)
            Begin(ShortHits(null, others, 1), "몬스터 행동 중 피격(DOT 등)");
    }

    // ── 테스트 API ──
    // 실제 HandManager.UseCard 경로로 대표 카드 1장을 첫 사용 가능 적에게 사용한다. 예약되면 HP/마나/더미는 타격 전까지 불변.
    // cardId: 특정 카드만(null이면 deferredCardIds 순 첫 사용 가능 카드). targetSlot: battle.enemies 순번(-1이면 첫 사용 가능 적).
    public string PlayRepresentativeAttack(string cardId = null, int targetSlot = -1)
    {
        if (hand == null || battle == null || effects == null) return "FAIL: 연결 없음";
        if (!hand.CanUseCards()) return "FAIL: 카드 사용 불가 상태(턴/드로우/잠금)";
        CardTarget target = null;
        if (targetSlot >= 0 && targetSlot < battle.enemies.Count) target = battle.enemies[targetSlot];
        else
            for (int i = 0; i < battle.enemies.Count && target == null; i++)
                if (battle.enemies[i] != null && battle.enemies[i].IsAvailable()) target = battle.enemies[i];
        if (target == null || !target.IsAvailable()) return "FAIL: 대상 없음";
        CardView view = null;
        if (!string.IsNullOrEmpty(cardId)) view = hand.FindHandCard(c => c.cardId == cardId && Usable(c, target));
        for (int i = 0; i < deferredCardIds.Count && view == null && string.IsNullOrEmpty(cardId); i++)
        {
            string id = deferredCardIds[i];
            view = hand.FindHandCard(c => c.cardId == id && Usable(c, target));
        }
        if (view == null) return "FAIL: 손패에 사용 가능한 대표 카드(" + string.Join(",", deferredCardIds) + ") 없음";
        string id2 = view.card.cardId;
        battle.SelectedTarget = target;
        bool ok = hand.UseCard(view, target);
        if (!ok) return "FAIL: UseCard 거절";
        return (HasPendingCard ? "OK 예약: " : "OK 즉시(예약 안 됨): ") + id2 + " → " + target.name + " / " + LastPresentation;
    }

    // 손패의 특정 카드를 실제 UseCard 경로로 사용(광역·랜덤 전조 재현용). targetSlot -1 = 대상 없이 드롭한 것과 같음.
    public string PlayCardById(string cardId, int targetSlot = -1)
    {
        if (hand == null || battle == null || effects == null) return "FAIL: 연결 없음";
        if (!hand.CanUseCards()) return "FAIL: 카드 사용 불가 상태(턴/드로우/잠금/커튼)";
        CardTarget target = targetSlot >= 0 && targetSlot < battle.enemies.Count ? battle.enemies[targetSlot] : null;
        CardView view = hand.FindHandCard(c => c.cardId == cardId && Usable(c, target));
        if (view == null) return "FAIL: 손패에 사용 가능한 " + cardId + " 없음";
        if (!hand.UseCard(view, target)) return "FAIL: UseCard 거절";
        return (HasPendingCard ? "OK 예약: " : "OK 즉시(예약 안 됨): ") + cardId + " / " + LastCueResult + " / " + LastPresentation;
    }

    // 재현용: 카드 ID를 임시 카드(temporary)로 손패에 넣는다. 기존 HandManager.GiveCard 경로(손패 상한 규칙 그대로).
    public string GiveTestCard(string cardId)
    {
        if (effects == null || effects.database == null || effects.database.FindCard(cardId) == null) return "FAIL: 카드 없음 " + cardId;
        effects.AddCard(cardId, false);
        return "OK: " + cardId + " 손패 추가(임시)";
    }

    bool Usable(CardDefinition c, CardTarget target)
    {
        string reason;
        return effects.CanUse(c, target, out reason);
    }

    // 중복 임팩트 시험: 공격자 AnimationEvent를 n번 강제로 보낸다(타이머 fallback과 함께 와도 확정 1회여야 함).
    public int SimulateImpactEvents(int count)
    {
        CombatActor3D a = world != null ? world.PlayerActor() : null;
        if (a == null || a.Animator == null) return 0;
        CombatAnimationRelay relay = a.Animator.GetComponent<CombatAnimationRelay>();
        if (relay == null) return 0;
        for (int i = 0; i < count; i++) relay.AttackImpact();
        return count;
    }

    // 규칙 호출 없이 시각 클로즈업만(검증 씬용). monsterSlot = battle.enemies 순번.
    public string PreviewAttack(int monsterSlot)
    {
        if (world == null) return "FAIL: world 없음";
        CombatActor3D attacker = world.PlayerActor();
        CombatActor3D target = null;
        if (battle != null && monsterSlot >= 0 && monsterSlot < battle.enemies.Count) target = world.FindActor(battle.enemies[monsterSlot]);
        if (attacker == null || target == null) return "FAIL: 3D 개체 없음(prefab 미연결/슬롯 비활성)";
        CancelPresentation("미리보기");
        Begin(CardCloseup(attacker, target), "미리보기", CloseupSeconds(Timing(attacker)));
        return "OK";
    }

    // ── 실행 ──
    void Begin(IEnumerator body, string label) { Begin(body, label, ShortSeconds()); }

    // expectedSeconds: 이 연출 본문의 예상 길이. 마감 = 예상 + 여유, 단 절대 상한 이내.
    void Begin(IEnumerator body, string label, float expectedSeconds)
    {
        if (routine != null) CancelPresentation("교체");
        LastPresentation = label;
        PresentationCount++;
        routineStarted = Time.unscaledTime;
        LastDeadlineSeconds = Mathf.Min(expectedSeconds + Mathf.Max(0, timeoutMargin), maxPresentationSeconds);
        BusyDeadline = routineStarted + LastDeadlineSeconds;
        routine = StartCoroutine(Run(body));
    }

    bool bodyCompleted; // 연출 본문이 끝(줌아웃 완료)까지 정상 진행했는지. 조기 yield break면 false → 강제 Idle
    IEnumerator Run(IEnumerator body)
    {
        bodyCompleted = false;
        yield return body;
        if (bodyCompleted) yield return HoundFollowups();
        routine = null;
        RestoreAll(!bodyCompleted);
    }

    [Header("사냥개 추가 타격")]
    [Range(.02f,.2f)] public float houndHitStopSeconds = .09f;
    [Range(.2f,1f)] public float houndPoseHoldSeconds = .6f;
    ArcherCardEffects.Strike activeHoundStrike;

    void HoundStageDim(float k, CombatActor3D target)
    {
        if (stageDim && impactEffects != null && SceneDirect && world.sceneRig != null)
            impactEffects.SetStageDim(world.sceneRig.stageRoot, k);
        world.ForEachActor(a=>a.SetTint(a==target ? Color.white : Color.Lerp(Color.white,dimTint,k)));
    }

    IEnumerator HoundFollowups()
    {
        var queue = effects.archerEffects.pendingStrikes;
        var dog = world.GetComponent<HoundCompanionView>();
        if (queue.Count == 0) yield break;
        // Additional bites are separate beats, while the existing card input lock remains held.
        BusyDeadline = Time.unscaledTime + Mathf.Min(25f, queue.Count * 1.8f + 1f);
        ReleaseAllPoses();
        world.ForEachActor(a => a.ResetPresentation(true));
        while (queue.Count > 0)
        {
            var strike = queue.Dequeue();
            if (strike.target == null || !strike.target.IsAvailable() || (strike.target is BattleMonster monster && monster.life != strike.life)) strike.target = effects.RandomTarget();
            if (strike.target is BattleMonster current) strike.life = current.life;
            var target = world.FindActor(strike.target);
            if (dog == null || dog.Model == null || target == null || !world.IsAlive(target))
            { effects.archerEffects.ResolveStrike(effects, strike); continue; }
            activeHoundStrike = strike;
            dog.driven = true;
            Camera cam = world.Camera;
            Vector3 home = world.BaseWorldPosition;
            Quaternion rotation = world.BaseWorldRotation;
            float fov = world.BaseFov;
            Vector3 direction = Flat(target.Home - dog.Model.transform.position).normalized;
            Vector3 move = direction * Mathf.Min(maxCloseupApproach, Mathf.Max(0f, Flat(target.Home - dog.Model.transform.position).magnitude - 2f));
            Bounds bounds = dog.Model.GetComponentInChildren<Renderer>().bounds;
            bounds.center += move;
            bounds.Encapsulate(BodyBounds(target));
            bounds.Expand(.3f);
            Vector3 close;
            float closeFov = fov * .75f;
            if (!world.FitBounds(bounds, rotation, closeFov, closeupSafeViewport, minCameraDistance, out close)) { close=home;closeFov=fov; }
            InCloseup = true;
            for(float t=0;t<.14f;t+=Time.unscaledDeltaTime)
            {
                float k=Smooth(t/.14f);dog.VisualOffset=move*k;HoundStageDim(k,target);
                cam.transform.position=Vector3.Lerp(home,close,k);cam.fieldOfView=Mathf.Lerp(fov,closeFov,k);
                yield return null;
            }
            dog.VisualOffset=move;cam.transform.position=close;cam.fieldOfView=closeFov;HoundStageDim(1f,target);
            var anim=dog.Animation;
            if(anim!=null){anim.speed=2.5f;anim.Play("Attack",0,0);}
            yield return Wait(.22f);
            if (!world.IsAlive(target)) { effects.archerEffects.ResolveStrike(effects,strike);activeHoundStrike=null;dog.RestorePose();continue; }
            float damage=effects.archerEffects.ResolveStrike(effects,strike);
            activeHoundStrike=null;
            if(anim!=null){anim.speed=1;anim.PlayInFixedTime("Attack",0,.55f);anim.Update(0);anim.speed=0;}
            ImpactVisual(null,target,damage,true,true,strike.target.Health<=0,false);
            // Both silhouettes stop at their authored contact poses, including legacy animation mode.
            target.HoldContactPose(true,hitPeakFallback);SetPosePaused(target,true);
            yield return HitStop(houndHitStopSeconds);
            float hold = strike.target.Health <= 0 ? Mathf.Max(killHoldSeconds,houndPoseHoldSeconds) : houndPoseHoldSeconds;
            yield return Wait(hold);
            for(float t=0;t<.16f;t+=Time.unscaledDeltaTime)
            {
                float k=1-Smooth(t/.16f);dog.VisualOffset=move*k;HoundStageDim(k,target);
                cam.transform.position=Vector3.Lerp(home,close,k);cam.fieldOfView=Mathf.Lerp(fov,closeFov,k);
                yield return null;
            }
            dog.RestorePose();ReleaseAllPoses();world.ResetCamera();HoundStageDim(0f,target);
            world.ForEachActor(a=>a.ResetPresentation(true));
        }
    }

    // ── 공통 클로즈업 Shot ──
    class Shot
    {
        public CombatActor3D attacker;
        public List<CombatActor3D> coAttackers = new List<CombatActor3D>();
        public List<CombatActor3D> targets = new List<CombatActor3D>();
        public List<Vector3> targetMoves = new List<Vector3>();
        public Vector3 attackerMove, dir;
        public Vector3 basePos, closePos;
        public Quaternion baseRot, closeRot;
        public float baseFov, closeFov;
        public bool aborted;
        public Dictionary<CombatActor3D, Vector3> recoil = new Dictionary<CombatActor3D, Vector3>(); // 피격 반동(유지 → 줌아웃과 함께 복귀)
    }

    // 압축 오프셋 계산 + 오프셋 적용 후 bounds 합집합 프레이밍. 실제 Home(슬롯)은 바꾸지 않는다.
    // compressTargets: 단일 대상이면 대상도 공격자 쪽으로 일부 이동. 그룹은 공격자만 가장 가까운 대상 쪽으로.
    Shot PrepareShot(CombatActor3D attacker, List<CombatActor3D> coAttackers, List<CombatActor3D> targets, bool compressTargets)
    {
        Shot s = new Shot { attacker = attacker };
        if (coAttackers != null) s.coAttackers.AddRange(coAttackers);
        s.targets.AddRange(targets);
        bool ranged = IsRanged(attacker);
        float gap = ranged ? rangedGap : meleeGap;
        CombatActor3D nearest = null;
        float best = float.MaxValue;
        for (int i = 0; i < targets.Count; i++)
        {
            float d = Flat(targets[i].Home - attacker.Home).magnitude;
            if (d < best) { best = d; nearest = targets[i]; }
        }
        Vector3 toward = nearest != null ? Flat(nearest.Home - attacker.Home) : Vector3.zero;
        float dist = toward.magnitude;
        s.dir = dist > 1e-4f ? toward / dist : Vector3.zero;
        float minDist = minContactDistance;
        if (!snappyCombat && !attacker.IsPlayer && nearest != null)
        {
            // 몬스터 근접(짝손이 손 등): 고정 거리 대신 두 몸 bounds의 진행 방향 반폭 합 → 실루엣이 맞닿는 거리.
            gap = HalfWidth(BodyBounds(attacker), s.dir) + HalfWidth(BodyBounds(nearest), s.dir) + monsterContactSlack;
            minDist = 0.3f;
        }
        float compress = Mathf.Max(0f, dist - Mathf.Max(minDist, gap));
        if (snappyCombat) compress = Mathf.Min(compress, maxCloseupApproach);
        float share = !snappyCombat && compressTargets && targets.Count == 1 ? targetCompressShare : 0f;
        s.attackerMove = s.dir * compress * (1f - share);
        for (int i = 0; i < targets.Count; i++) s.targetMoves.Add(i == 0 && targets.Count == 1 ? -s.dir * compress * share : Vector3.zero);

        // 프레이밍: 몸 bounds(SkinnedMesh)만 — 검·활·지팡이(MeshRenderer)는 넣지 않아 공격 준비 자세의 무기 때문에 카메라가 뒤로 밀리지 않는다.
        // 공격자(이동 후 + 접촉 내딛기) + 동반 공격자 + 대상(이동 후). 무기는 두 몸 사이에서 보인다.
        Bounds ab = BodyBounds(attacker);
        Vector3 shiftA = s.attackerMove - attacker.Offset;
        Bounds fit = new Bounds(ab.center + shiftA, ab.size);
        if (!ranged) fit.Encapsulate(new Bounds(ab.center + shiftA + s.dir * contactLunge, ab.size));
        for (int i = 0; i < s.coAttackers.Count; i++) fit.Encapsulate(BodyBounds(s.coAttackers[i]));
        for (int i = 0; i < targets.Count; i++)
        {
            Bounds tb = BodyBounds(targets[i]);
            fit.Encapsulate(new Bounds(tb.center + s.targetMoves[i] - targets[i].Offset, tb.size));
        }
        fit.Expand(fit.size * fitPadding);

        s.basePos = world.BaseWorldPosition;   // CombatSceneRig Home(씬 카메라 저장값)
        s.baseRot = world.BaseWorldRotation;
        s.baseFov = world.BaseFov;
        s.closeRot = s.baseRot * Quaternion.Euler(closeupExtraPitch, 0, 0);
        s.closeFov = s.baseFov * closeupFovScale;
        LastCloseupFitted = world.FitBounds(fit, s.closeRot, s.closeFov, closeupSafeViewport, minCameraDistance, out s.closePos);
        if (!LastCloseupFitted) { s.closePos = s.basePos; s.closeRot = s.baseRot; s.closeFov = s.baseFov; }
        lastFit = fit;
        return s;
    }
    Bounds lastFit;

    static Vector3 Flat(Vector3 v) { v.y = 0; return v; }

    static float HalfWidth(Bounds b, Vector3 dir)
    {
        return Mathf.Abs(dir.x) * b.extents.x + Mathf.Abs(dir.z) * b.extents.z;
    }

    // 몸 bounds: 활성 SkinnedMeshRenderer 합집합(무기 MeshRenderer 제외). 없으면 전체 WorldBounds.
    Bounds BodyBounds(CombatActor3D a)
    {
        SkinnedMeshRenderer[] skins = a.GetComponentsInChildren<SkinnedMeshRenderer>(false);
        bool any = false;
        Bounds b = new Bounds();
        for (int i = 0; i < skins.Length; i++)
        {
            if (skins[i] == null || !skins[i].enabled) continue;
            if (!any) { b = skins[i].bounds; any = true; }
            else b.Encapsulate(skins[i].bounds);
        }
        return any ? b : a.WorldBounds();
    }

    bool Participant(Shot s, CombatActor3D a)
    {
        return a == s.attacker || s.coAttackers.Contains(a) || s.targets.Contains(a);
    }

    // 줌인: 오프셋·비참여 tint·배경 dim·표찰 숨김·잠금 → 안정 정지. valid가 false면 s.aborted.
    IEnumerator ZoomIn(Shot s, System.Func<bool> valid)
    {
        InCloseup = true;
        Lock();
        if (hidePlatesDuringCloseup && stage != null && stage.plateGroup != null && !platesHiddenByMe)
        {
            savedPlateAlpha = stage.plateGroup.alpha > 0 ? stage.plateGroup.alpha : 1f;
            stage.plateGroup.alpha = 0f;
            platesHiddenByMe = true;
        }
        world.ForEachActor(a => a.SetTint(Participant(s, a) ? Color.white : dimTint));
        shotHits.Clear();
        if (impactEffects != null)
        {
            impactEffects.Setup(world.Camera, EffectLayer());
            impactEffects.Prewarm(Chest(s.targets.Count > 0 ? s.targets[0] : s.attacker)); // 첫 명중 프레임의 셰이더/클립 생성 지연 제거
        }
        Camera cam = world.Camera;
        for (float t = 0; t < zoomInTime; t += Time.unscaledDeltaTime)
        {
            if (!ShotAlive(s) || (valid != null && !valid())) { s.aborted = true; yield break; }
            float k = Smooth(t / zoomInTime);
            ApplyShot(s, cam, k);
            yield return null;
        }
        ApplyShot(s, cam, 1f);
        LastCloseupViewport = world.ViewportExtent(lastFit);
        // 카메라 안정: 공격 시작 전 완전히 멈춘 구도
        for (float t = 0; t < stabilizeSeconds; t += Time.unscaledDeltaTime)
        {
            if (!ShotAlive(s) || (valid != null && !valid())) { s.aborted = true; yield break; }
            yield return null;
        }
    }

    void ApplyShot(Shot s, Camera cam, float k)
    {
        if (cam != null)
        {
            cam.transform.SetPositionAndRotation(Vector3.Lerp(s.basePos, s.closePos, k), Quaternion.Slerp(s.baseRot, s.closeRot, k));
            cam.fieldOfView = Mathf.Lerp(s.baseFov, s.closeFov, k);
        }
        SetDim(DimAlpha * k);
        if (stageDim && impactEffects != null && SceneDirect && world.sceneRig != null) impactEffects.SetStageDim(world.sceneRig.stageRoot, k);
        if (world.IsAlive(s.attacker)) s.attacker.Offset = s.attackerMove * k + Recoil(s, s.attacker) * k;
        for (int i = 0; i < s.targets.Count; i++) if (world.IsAlive(s.targets[i])) s.targets[i].Offset = (s.targetMoves[i] + Recoil(s, s.targets[i])) * k;
        // 비참여 배우가 공격 경로를 가리지 않게 깊이 뒤로(카메라 forward 수평). 슬롯/Home 불변, RestoreAll의 ResetPresentation이 원복.
        if (nonParticipantDepth > 0f)
        {
            Vector3 back = Flat(s.baseRot * Vector3.forward);
            back = back.sqrMagnitude > 1e-4f ? back.normalized * nonParticipantDepth : Vector3.zero;
            world.ForEachActor(a => { if (a != null && !Participant(s, a) && world.IsAlive(a)) a.Offset = back * k; });
        }
    }

    bool ShotAlive(Shot s)
    {
        if (!world.IsAlive(s.attacker)) return false;
        for (int i = 0; i < s.targets.Count; i++) if (!world.IsAlive(s.targets[i])) return false;
        return true;
    }

    // 공격 자세 hold(일반 poseHold, 실제 사망 확인 시 killHold) + 약한 카메라 반동 감쇠.
    // 명중을 받은 배우(이번 Shot). Hold에서 Hit 정점 정지·플레이어 임시 반동에 쓴다.
    readonly List<CombatActor3D> shotHits = new List<CombatActor3D>();

    IEnumerator Hold(Shot s, CombatActor3D attacker, List<CombatActor3D> co, bool kill)
    {
        float hold = kill ? killHoldSeconds : poseHoldSeconds;
        SetPosePaused(attacker, true);
        if (co != null) for (int i = 0; i < co.Count; i++) SetPosePaused(co[i], true);
        Camera cam = world.Camera;
        bool peakPaused = false;
        for (float t = 0; t < hold; t += Time.unscaledDeltaTime)
        {
            if (s != null && cam != null)
            {
                float a = t < shakeSeconds ? impactShake * (1 - t / shakeSeconds) : 0;
                cam.transform.position = s.closePos + (Vector3)(ShakeOffset() * a);
            }
            for (int i = 0; i < shotHits.Count; i++)
            {
                CombatActor3D h = shotHits[i];
                if (!world.IsAlive(h)) continue;
                // 대상 Hit 정점에서 자세 정지(공격 자세와 함께 읽히게)
                if (!peakPaused && t >= HitPeak(h)) SetPosePaused(h, true);
                // [임시] 플레이어 Hit 미확정: 공격 방향으로 짧게 밀렸다 돌아오는 절차 반동
                if (NeedsRecoil(h) && s != null)
                {
                    // 밀린 위치를 Hold 끝까지 유지, 원위치 복귀는 줌아웃(ApplyShot의 k)과 함께
                    s.recoil[h] = s.dir * heroRecoil;
                    h.Offset = ShotMove(s, h) + s.dir * heroRecoil * RecoilCurve(t);
                }
            }
            if (!peakPaused && shotHits.Count > 0 && t >= MaxPeak()) peakPaused = true;
            yield return null;
        }
        if (s != null && cam != null) cam.transform.position = s.closePos;
        // Hold through the short camera return; RestoreAll releases and returns to Idle.
        if (!snappyCombat)
        {
            for (int i = 0; i < shotHits.Count; i++)
                if (world.IsAlive(shotHits[i])) SetPosePaused(shotHits[i], false);
            SetPosePaused(attacker, false);
            if (co != null) for (int i = 0; i < co.Count; i++) SetPosePaused(co[i], false);
        }
    }

    // 원본 Hit 미확정(플레이어 정지 fallback) 또는 profile 없는 배우만 임시 반동. 원본 Hit가 있는 대상은 정점 정지만.
    bool NeedsRecoil(CombatActor3D a)
    {
        return heroRecoil > 0f && a != null && (a.IsPlayer || a.MotionProfile == null);
    }

    float HitPeak(CombatActor3D a)
    {
        CombatMotionProfile p = a.MotionProfile;
        return p != null && p.hitPeakSeconds > 0f ? p.hitPeakSeconds : hitPeakFallback;
    }

    float MaxPeak()
    {
        float m = 0f;
        for (int i = 0; i < shotHits.Count; i++) if (shotHits[i] != null) m = Mathf.Max(m, HitPeak(shotHits[i]));
        return m;
    }

    static float RecoilCurve(float t)
    {
        const float push = 0.06f;
        return t < push ? Smooth(t / push) : 1f; // 밀린 채 유지(복귀는 줌아웃)
    }

    static Vector3 Recoil(Shot s, CombatActor3D a)
    {
        Vector3 r;
        return s.recoil.TryGetValue(a, out r) ? r : Vector3.zero;
    }

    Vector3 ShotMove(Shot s, CombatActor3D a)
    {
        if (a == s.attacker) return s.attackerMove;
        int i = s.targets.IndexOf(a);
        return i >= 0 ? s.targetMoves[i] : Vector3.zero;
    }

    IEnumerator ZoomOut(Shot s)
    {
        Camera cam = world.Camera;
        for (float t = 0; t < zoomOutTime; t += Time.unscaledDeltaTime)
        {
            float k = 1f - Smooth(t / zoomOutTime);
            ApplyShot(s, cam, k);
            yield return null;
        }
        ApplyShot(s, cam, 0f);
        // 이후 Run → RestoreAll이 Rig Home으로 정확히 복귀(누적 이동 없음)·tint·dim·Idle 복구.
    }

    // 명중 1프레임: 섬광·방향선·SFX(ImpactEffects) + Hit·재질 강조·숫자(기존 Impact). 규칙 값은 읽기만.
    void ImpactVisual(CombatActor3D attacker, CombatActor3D target, float damage, bool number, bool melee, bool killed, bool blockedOnly)
    {
        if (target == null) return;
        if (impactEffects != null)
        {
            impactEffects.Setup(world.Camera, EffectLayer());
            Vector3 point, from;
            ContactPoints(attacker, target, out point, out from);
            var kind = killed ? CombatImpactEffects.Kind.Kill : blockedOnly ? CombatImpactEffects.Kind.Guard : CombatImpactEffects.Kind.Hit;
            float bodyHeight = BodyBounds(target).size.y;
            impactEffects.HitAt(point, from, kind, melee, attacker != null, Mathf.Max(0.3f, bodyHeight * flashBodyRatio));
        }
        if (!shotHits.Contains(target)) shotHits.Add(target);
        numberAwayFrom = attacker != null && world.IsAlive(attacker) ? Chest(attacker) : (Vector3?)null;
        Impact(target, damage, number);
        numberAwayFrom = null;
        if (snappyCombat && InCloseup)
        {
            if (attacker != null) { attacker.HoldContactPose(false); SetPosePaused(attacker, true); }
            target.HoldContactPose(true, hitPeakFallback);
            SetPosePaused(target, true);
        }
    }

    // 몸 bounds 기준 가슴(몸 높이 55%). HeadAnchor는 계약 2m(검 포함)라 실제 몸(약1.2m)보다 높아 쓰지 않는다.
    Vector3 Chest(CombatActor3D a)
    {
        Bounds b = BodyBounds(a);
        return new Vector3(b.center.x, b.min.y + b.size.y * 0.55f, b.center.z);
    }

    // 공격자의 무기 끝: 무기 MeshRenderer(몸 SkinnedMesh가 아닌 것)의 메시 로컬 bounds 8꼭짓점을 월드로 옮겨
    // 대상 몸 중심 방향으로 가장 멀리 나간 점. 무기가 없으면(몬스터 손 등) 몸 bounds에서 대상 쪽 가장 가까운 점.
    Vector3 WeaponTip(CombatActor3D attacker, Vector3 toward)
    {
        Vector3 origin = Chest(attacker);
        Vector3 dir = toward - origin;
        bool found = false;
        Vector3 best = origin;
        float bestDot = float.MinValue;
        // 플레이어만: 무기는 별도 MeshRenderer(3D_PLAYER_AUDIT: 검·활·화살·지팡이). 몬스터는 몸(손) 앞면.
        MeshRenderer[] weapons = attacker.IsPlayer ? attacker.GetComponentsInChildren<MeshRenderer>(false) : new MeshRenderer[0];
        for (int i = 0; i < weapons.Length; i++)
        {
            MeshRenderer r = weapons[i];
            if (r == null || !r.enabled) continue;
            MeshFilter mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            Bounds lb = mf.sharedMesh.bounds;
            Matrix4x4 m = r.localToWorldMatrix;
            for (int c = 0; c < 8; c++)
            {
                Vector3 local = lb.center + Vector3.Scale(lb.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                Vector3 w = m.MultiplyPoint3x4(local);
                float d = Vector3.Dot(w - origin, dir);
                if (d > bestDot) { bestDot = d; best = w; found = true; }
            }
        }
        if (found) return best;
        return BodyBounds(attacker).ClosestPoint(toward);
    }

    // 명중점: 공격자 무기 끝(또는 몸 앞면)에서 가장 가까운 피격자 몸 표면 점. 무기 끝이 몸 안에 들어가 있으면 그 점 그대로.
    void ContactPoints(CombatActor3D attacker, CombatActor3D target, out Vector3 hit, out Vector3 from)
    {
        Bounds tb = BodyBounds(target);
        Vector3 tip = attacker != null && world.IsAlive(attacker) ? WeaponTip(attacker, tb.center) : tb.center + Vector3.up * tb.extents.y;
        hit = tb.ClosestPoint(tip);
        // 표면이 몸 bounds 위/아래 끝에 걸리면 실루엣 밖 공중에 뜨므로 몸 높이 15~85% 안으로
        hit.y = Mathf.Clamp(hit.y, tb.min.y + tb.size.y * 0.15f, tb.min.y + tb.size.y * 0.85f);
        Vector3 d = Flat(hit - (attacker != null ? Chest(attacker) : tb.center - Vector3.forward));
        if (d.sqrMagnitude < 1e-4f) d = Vector3.right;
        from = hit - d.normalized * 1.2f; // 방향선·궤적은 접촉 높이에서 공격 방향으로
    }

    Vector3 HitPoint(CombatActor3D target, CombatActor3D attacker)
    {
        Vector3 hit, from;
        ContactPoints(attacker, target, out hit, out from);
        return hit;
    }

    float Radius(CombatActor3D a)
    {
        Bounds b = a.WorldBounds();
        return Mathf.Clamp(Mathf.Max(b.extents.x, b.extents.z), 0.3f, 1.2f);
    }

    int EffectLayer()
    {
        if (world != null && world.sceneRig != null) return world.sceneRig.stageLayer;
        return world != null && world.Camera != null ? world.Camera.gameObject.layer : 0;
    }

    struct HitInfo { public CombatActor3D actor; public float damage; public bool killed; }

    List<HitInfo> HitList(List<KeyValuePair<CardTarget, float>> damaged, CardTarget exclude)
    {
        var list = new List<HitInfo>();
        for (int i = 0; i < damaged.Count; i++)
        {
            if (damaged[i].Key == exclude) continue;
            CombatActor3D a = world.FindActor(damaged[i].Key);
            if (a != null) list.Add(new HitInfo { actor = a, damage = damaged[i].Value, killed = damaged[i].Key.Health <= 0f });
        }
        return list;
    }

    // ── 카드: 단일 대상 직접 공격 ──
    IEnumerator CardCloseup(CombatActor3D attacker, CombatActor3D target)
    {
        Shot s = PrepareShot(attacker, null, new List<CombatActor3D> { target }, true);
        Motion m = MotionFor(attacker, pending != null ? pending.card : null);
        float skip = LeadSkip(m);
        int events = attacker.ImpactEventCount;
        // 공격 클립을 줌인과 함께 시작(조명 전조 완료 뒤): 줌 완료 → 접촉 ≤ contactAfterZoom. 접촉 프레임·재생 속도 불변.
        attacker.PlayAttack(m.start + skip, m.rate);
        float t0 = Time.unscaledTime;
        if (pending != null) MarkAttackStart();
        yield return ZoomIn(s, null);
        if (s.aborted) yield break;
        LastZoomToContactPlanned = Mathf.Max(0f, m.contact - skip - (Time.unscaledTime - t0));

        bool launched = false, swung = false;
        float contactAt = m.contact - skip, releaseAt = m.release - skip;
        for (float t = Time.unscaledTime - t0; t < contactAt; t = Time.unscaledTime - t0)
        {
            if (!Valid(attacker, target)) yield break;
            if (!snappyCombat && !m.ranged && attacker.ImpactEventCount != events) break; // AnimationEvent 접촉이 먼저 오면 그 시점
            if (!swung && t >= (m.ranged ? releaseAt : contactAt - 0.12f)) { swung = true; AttackSfx(attacker, !m.ranged); }
            if (m.projectile && !launched && t >= releaseAt)
            {
                launched = true;
                LaunchVolley(attacker, new List<CombatActor3D> { target }, Mathf.Max(0.02f, contactAt - t), false);
            }
            if (!m.ranged) attacker.Offset = s.attackerMove + s.dir * contactLunge * Smooth(t / Mathf.Max(0.01f, contactAt));
            yield return null;
        }
        if (!swung) { swung = true; AttackSfx(attacker, !m.ranged); }
        if (!m.ranged) attacker.Offset = s.attackerMove + s.dir * contactLunge;
        // 줌이 길어 발사 시각을 이미 지났으면: 최소 비행 보장 후 확정(숫자가 발사체보다 먼저 뜨지 않게)
        if (m.projectile && !launched)
        {
            launched = true;
            LaunchVolley(attacker, new List<CombatActor3D> { target }, minProjectileFlight, false);
            yield return Wait(minProjectileFlight);
            if (!Valid(attacker, target)) yield break;
        }

        // 규칙 확정(예약이 있을 때만, 1회). 실패하면 미확정 취소로 끝낸다.
        float damage = 0;
        bool killed = false;
        List<HitInfo> others = new List<HitInfo>();
        if (pending != null)
        {
            BattleMonster primary = pending.target;
            if (!CommitPending()) yield break;
            var damaged = DamagedEnemies();
            for (int i = 0; i < damaged.Count; i++) if (damaged[i].Key == primary) damage = damaged[i].Value;
            killed = primary != null && primary.Health <= 0f;
            others = HitList(damaged, primary);
        }
        // 같은 프레임: 섬광·방향선·Hit·숫자·SFX
        ImpactVisual(attacker, target, damage, true, !m.ranged, killed, false);
        for (int i = 0; i < others.Count; i++) ImpactVisual(null, others[i].actor, others[i].damage, true, false, others[i].killed, false);
        yield return HitStop();
        yield return Hold(s, attacker, null, killed);
        yield return Wait(snappyCombat ? snappyRecoverySeconds : Timing(attacker).returnAfterImpact);
        yield return ZoomOut(s);
        bodyCompleted = true;
    }

    // ── 몬스터 → 플레이어: 카드와 같은 흐름. 접촉 시점에 WindupPending 해제 → TurnManager가 Act() 1회 → 결과로 명중 표시 ──
    IEnumerator EnemyCloseup(CombatActor3D attacker, CombatActor3D player, List<CombatActor3D> co)
    {
        // 조명 전조(플레이어 점등) 후 줌인
        yield return Wait(cueToken != 0 ? enemyCueSeconds : 0f);
        Shot s = PrepareShot(attacker, co, new List<CombatActor3D> { player }, true);
        Motion m = MotionFor(attacker);
        float skip = LeadSkip(m);
        int events = attacker.ImpactEventCount;
        attacker.PlayAttack(m.start + skip, m.rate); // 줌인과 함께 시작(카드와 같은 계약)
        for (int i = 0; i < co.Count; i++) if (world.IsAlive(co[i])) co[i].PlayAttack(MotionFor(co[i]).start + skip, MotionFor(co[i]).rate);
        float t0 = Time.unscaledTime;
        yield return ZoomIn(s, null);
        if (s.aborted) { WindupPending = false; yield break; }

        bool swung = false;
        float contactAt = m.contact - skip;
        for (float t = Time.unscaledTime - t0; t < contactAt && (snappyCombat || attacker.ImpactEventCount == events); t = Time.unscaledTime - t0)
        {
            if (!world.IsAlive(attacker)) { WindupPending = false; yield break; }
            if (!swung && t >= contactAt - 0.12f) { swung = true; AttackSfx(attacker, !m.ranged); }
            attacker.Offset = s.attackerMove + s.dir * contactLunge * Smooth(t / Mathf.Max(0.01f, contactAt));
            yield return null;
        }
        if (!swung && world.IsAlive(attacker)) { swung = true; AttackSfx(attacker, !m.ranged); }
        // 접촉: 이 시점까지 HP/방어 불변이어야 한다(위반 기록). 이제 Act 1회 허용.
        bool early = !Mathf.Approximately(battle.Health, windupHpStart) || !Mathf.Approximately(battle.Block, windupBlockStart);
        if (early) WindupViolations++;
        LastWindupLog += " → 접촉 HP " + battle.Health + (early ? " [위반: 접촉 전 변화]" : " (불변)");
        WindupPending = false;
        for (float t = 0; !enemyActed && t < enemyActedWait; t += Time.unscaledDeltaTime) yield return null;

        bool killed = false;
        if (enemyActed)
        {
            killed = battle.Health <= 0f;
            int shown = Mathf.Clamp(actedHits, 1, Mathf.Max(1, maxVisualHits));
            bool blockedOnly = !actedPlayerHit || actedPlayerLoss <= 0.001f; // 방어도가 모두 막음(또는 0 피해)
            for (int h = 0; h < shown; h++)
            {
                // 다단(손끝 톡톡 2회 등): 한 컷 안에서 실제 타격 박자. 숫자는 Act 결과 총합을 첫 박에 1회.
                if (actedHits > 0) ImpactVisual(attacker, player, h == 0 ? actedPlayerLoss : 0, h == 0, true, killed && h == shown - 1, blockedOnly);
                if (h == 0) yield return HitStop();
                if (h + 1 < shown) yield return Wait(multiHitInterval);
            }
            if (actedOthers != null)
                for (int i = 0; i < actedOthers.Count; i++) ImpactVisual(null, actedOthers[i].Key, actedOthers[i].Value, true, false, false, false);
        }
        yield return Hold(s, attacker, co, killed);
        yield return Wait(snappyCombat ? snappyRecoverySeconds : enemyResultHold);
        yield return ZoomOut(s);
        bodyCompleted = true;
    }

    IEnumerator ShortHits(CombatActor3D attacker, List<KeyValuePair<CombatActor3D, float>> targets, int hits)
    {
        Vector3 lunge = Vector3.zero;
        if (attacker != null)
        {
            if (targets.Count > 0 && targets[0].Key != attacker) lunge = Lunge(attacker, targets[0].Key, shortLunge);
            // 접촉 직전 구간부터 재생: 접촉(attackStart+impact)이 shortImpactDelay 뒤 피격과 맞는다. 재생 속도는 그대로.
            float contact = attacker.IsPlayer
                ? Timing(attacker).attackStart + Timing(attacker).impactFallback
                : monsterAttackStart + enemyImpactFallback;
            attacker.PlayAttack(Mathf.Max(0f, contact - shortImpactDelay));
            AttackSfx(attacker, true);
        }
        for (float t = 0; t < shortImpactDelay; t += Time.unscaledDeltaTime)
        {
            if (attacker != null && world.IsAlive(attacker)) attacker.Offset = lunge * Smooth(t / shortImpactDelay);
            yield return null;
        }
        int shown = Mathf.Clamp(hits, 1, Mathf.Max(1, maxVisualHits));
        for (int h = 0; h < shown; h++)
        {
            for (int i = 0; i < targets.Count; i++)
                if (targets[i].Key != attacker) ImpactVisual(attacker, targets[i].Key, h == 0 ? targets[i].Value : 0, h == 0, attacker != null && !IsRanged(attacker), false, false);
            if (h + 1 < shown) yield return Wait(multiHitInterval);
        }
        for (int i = 0; i < targets.Count; i++)
            if (targets[i].Key == attacker) Impact(attacker, targets[i].Value, true);
        float rest = Mathf.Max(0.05f, shortDuration - shortImpactDelay);
        for (float t = 0; t < rest; t += Time.unscaledDeltaTime)
        {
            if (attacker != null && world.IsAlive(attacker)) attacker.Offset = lunge * (1 - Smooth(t / rest));
            yield return null;
        }
        bodyCompleted = true;
    }

    // ── 타이밍 예산(테스트 API) ──
    // 예산은 처치 hold(더 긴 쪽) 기준. profile이 없을 때의 테스트값 접촉 시각.
    public float CloseupSeconds(JobAttackTiming t)
    {
        return CloseupFrame() + Mathf.Max(0, t.impactFallback) + Mathf.Max(0, t.returnAfterImpact);
    }
    float CloseupFrame()
    {
        return zoomInTime + Mathf.Max(0, stabilizeSeconds) + Mathf.Max(0, hitStopSeconds)
            + Mathf.Max(poseHoldSeconds, killHoldSeconds) + zoomOutTime + 0.1f; // 0.1 = 프레임 경계 여유
    }
    // 실제 배우 기준(MotionProfile 접촉/발사 + 원거리 비행 포함).
    public float CloseupSecondsFor(CombatActor3D attacker)
    {
        if (attacker == null) return CloseupSeconds(warriorTiming);
        Motion m = MotionFor(attacker);
        return CloseupFrame() + m.contact + (attacker.IsPlayer ? Mathf.Max(0, Timing(attacker).returnAfterImpact) : enemyResultHold);
    }
    // 몬스터 클로즈업 예상 길이 = 조명 전조 + 줌인·안정·타격정지·hold(처치 기준)·줌아웃 + 실제 접촉 초(profile, 예: 1.03) + 다단 박자 + 결과 유지 + Act 대기 여유.
    // enemyActedWait 전체는 넣지 않는다(정상은 windup 해제 다음 프레임에 Act). 지원·준비 행동은 클로즈업 없이 즉시 Act(정책 유지).
    const float ActFrameAllowance = 0.1f;
    public float EnemySecondsFor(CombatActor3D attacker)
    {
        float contact = attacker != null ? MotionFor(attacker).contact : Mathf.Max(0f, enemyImpactFallback);
        return Mathf.Max(0, enemyCueSeconds) + CloseupFrame() + contact + ActFrameAllowance
            + Mathf.Max(0, maxVisualHits - 1) * multiHitInterval + Mathf.Max(0, enemyResultHold);
    }
    // 대표값(보고·예산 산정): 현재 무대의 몬스터 배우 중 가장 긴 접촉. 배우가 없으면 fallback 접촉.
    public float EnemySeconds()
    {
        float worst = EnemySecondsFor(null);
        if (world != null)
            world.ForEachActor(a => { if (a != null && !a.IsPlayer) worst = Mathf.Max(worst, EnemySecondsFor(a)); });
        return worst;
    }

    // ── 애니 계약: attacker.MotionProfile(분리 클립 내부 초) ──
    // profile 있음: 시작 0. 근접 접촉 = SafeImpact. 원거리 발사 = SafeLaunch, 도달(명중) = SafeImpact(발사 기록 없으면 발사 + projectileFlightSecondsFallback).
    // profile 없음: 임시 fallback(JobAttackTiming/monster 테스트값). 원본 전체 Take 오프셋(5.1/4.0)은 profile 연결 전까지만 쓰는 임시값.
    // ranged: 원거리 배우(구도·전진 없음). projectile: 이 공격이 발사체를 날리는지(궁수 전부, 마법사는 카드별 명시 목록).
    struct Motion { public bool hasProfile; public float start, release, contact; public bool ranged, projectile; public float rate; }

    // 마법사 카드의 즉발/투사체 구분: 카드 데이터(CSV)에 필드가 없어 이름 근거로만 명시한다. 목록에 없는 주문은 대상 위치 즉발.
    // 101 마력탄(탄)·109 화염구(구) = 투사체. 105 마력 폭발·110 냉기 발산 등은 즉발. 장르 일반론으로 전체를 단정하지 않는다.
    [Header("마법 카드 투사체 여부 [이름 근거, Inspector 조정]")]
    [Tooltip("발사체를 날리는 마법사 카드 ID. 그 밖의 마법사 공격 카드는 대상 위치 즉발(발사체 없음)")]
    public List<string> projectileSpellCardIds = new List<string> { "101", "109" };
    [Tooltip("발사 루프를 건너뛴 경우(줌이 길어 접촉 시각을 지남) 확정 전에 보장할 최소 비행 초")]
    public float minProjectileFlight = 0.12f;

    bool IsRanged(CombatActor3D a)
    {
        if (a == null || !a.IsPlayer) return false;
        CharacterClass c = (CharacterClass)a.Kind;
        return c == CharacterClass.Mage || c == CharacterClass.Archer;
    }

    Motion MotionFor(CombatActor3D a) { return MotionFor(a, null); }

    Motion MotionFor(CombatActor3D a, CardDefinition card)
    {
        Motion m = new Motion { ranged = IsRanged(a), rate = 1f };
        m.projectile = m.ranged && ((CharacterClass)a.Kind == CharacterClass.Archer || (card != null && projectileSpellCardIds.Contains(card.cardId)));
        CombatMotionProfile profile = a != null ? a.MotionProfile : null;
        if (profile != null)
        {
            m.hasProfile = true;
            m.start = 0f;
            if (m.ranged && !m.projectile) m.contact = m.release = profile.SafeLaunch; // 즉발 주문: 시전(발사) 순간 대상 위치에 명중
            else if (m.ranged)
            {
                // 계약: attackLaunchSeconds = 발사, attackImpactSeconds = 투사체 도달(명중 기준점).
                // 발사 기록이 없으면 SafeImpact를 발사로 보고 profile.projectileFlightSecondsFallback만큼 비행.
                m.release = profile.SafeLaunch;
                m.contact = profile.HasLaunch ? profile.SafeImpact : m.release + Mathf.Max(0.02f, profile.projectileFlightSecondsFallback);
            }
            else m.contact = m.release = profile.SafeImpact;
            return ApplySnappyTempo(m);
        }
        if (a != null && a.IsPlayer)
        {
            JobAttackTiming t = Timing(a);
            m.start = t.attackStart;
            m.release = Mathf.Max(0f, t.impactFallback);
            m.contact = m.projectile ? m.release + Mathf.Max(0.02f, projectileSeconds) : m.release;
        }
        else
        {
            m.start = monsterAttackStart;
            m.contact = m.release = Mathf.Max(0f, enemyImpactFallback);
        }
        return ApplySnappyTempo(m);
    }

    Motion ApplySnappyTempo(Motion m)
    {
        if (!snappyCombat) return m;
        float preparation = Mathf.Max(attackPreparationSeconds, zoomInTime + Mathf.Max(0f, stabilizeSeconds) + 0.06f);
        // Keep a readable flight after release, even when source preparation is compressed.
        float sourcePreparation = m.projectile ? m.release : m.contact;
        m.rate = Mathf.Clamp(sourcePreparation / Mathf.Max(0.05f, preparation), 1f, 8f);
        float flight = m.projectile ? Mathf.Max(minProjectileFlight, (m.contact - m.release) / m.rate) : 0f;
        m.release /= m.rate;
        m.contact = m.projectile ? m.release + flight : m.contact / m.rate;
        return m;
    }

    // 발사: 원본 Arrow 메시를 숨기고(ResetPresentation이 복구) 절차 발사체를 날린다.
    // 광역(확정 대상군): 대상마다 1발 → 착탄 대상군이 읽힘. 랜덤 후보군: 확정 전이므로 대상군 중앙으로 1발(특정 대상 표시 안 함).
    void LaunchVolley(CombatActor3D shooter, List<CombatActor3D> targets, float flight, bool candidates)
    {
        if (shooter == null || targets == null || targets.Count == 0) return;
        shooter.SetSourceProjectileHidden(true);
        if (impactEffects == null) return;
        bool spell = (CharacterClass)shooter.Kind == CharacterClass.Mage;
        if (candidates)
        {
            Vector3 c = Vector3.zero;
            for (int i = 0; i < targets.Count; i++) c += Chest(targets[i]);
            c /= targets.Count;
            impactEffects.Launch(WeaponTip(shooter, c), c, flight, spell);
            return;
        }
        for (int i = 0; i < targets.Count; i++)
            if (world.IsAlive(targets[i])) impactEffects.Launch(WeaponTip(shooter, Chest(targets[i])), HitPoint(targets[i], shooter), flight, spell);
    }

    // 연출 시작 offset 계약: 공격 클립은 줌인 시작과 함께 재생한다. 줌+안정 뒤 접촉까지 contactAfterZoom을 넘으면
    // 분리 클립 앞 준비 구간을 최대 maxStartSkip초 건너뛴다(PlayAttack(start+skip)). 클립 내부 접촉 초·재생 속도·게임 판정은 불변.
    // 원거리는 발사 시점을 넘어 건너뛰지 않는다.
    float LeadSkip(Motion m)
    {
        if (snappyCombat) return 0f;
        float available = zoomInTime + Mathf.Max(0f, stabilizeSeconds);
        float skip = Mathf.Clamp(m.contact - available - Mathf.Max(0f, contactAfterZoom), 0f, Mathf.Max(0f, maxStartSkip));
        if (m.projectile) skip = Mathf.Min(skip, Mathf.Max(0f, m.release - 0.05f));
        return skip;
    }
    public float LastZoomToContactPlanned { get; private set; } // 검증용: 줌 완료 → 접촉 예정 초(목표 ≤ .6)

    public string MotionReport(CombatActor3D a)
    {
        if (a == null) return "배우 없음";
        Motion m = MotionFor(a);
        return (m.hasProfile ? "profile" : "fallback(임시)") + " start " + m.start.ToString("0.00") + " skip " + LeadSkip(m).ToString("0.00") +
            " release " + m.release.ToString("0.00") + " contact " + m.contact.ToString("0.00") + (m.ranged ? " 원거리" : " 근접");
    }

    // 자세 유지: Actor.SetPosePaused. 멈춘 배우를 기억해 중단·취소 때도 반드시 해제(ResetPresentation도 해제한다).
    readonly List<CombatActor3D> paused = new List<CombatActor3D>();

    void SetPosePaused(CombatActor3D a, bool on)
    {
        if (a == null) return;
        a.SetPosePaused(on);
        if (on) { if (!paused.Contains(a)) paused.Add(a); }
        else paused.Remove(a);
    }

    void ReleaseAllPoses()
    {
        for (int i = 0; i < paused.Count; i++) if (paused[i] != null) paused[i].SetPosePaused(false);
        paused.Clear();
    }
    public float ShortSeconds()
    {
        return Mathf.Max(shortDuration, shortImpactDelay) + Mathf.Max(0, maxVisualHits - 1) * multiHitInterval;
    }
    public bool FitsBudget(float expectedSeconds) { return expectedSeconds + Mathf.Max(0, timeoutMargin) <= maxPresentationSeconds; }

    // 직업별·몬스터 예상 길이와 상한 충돌 여부. 문자열에 "초과"가 없으면 안전.
    public string TimingReport()
    {
        System.Text.StringBuilder b = new System.Text.StringBuilder();
        b.Append("상한 ").Append(maxPresentationSeconds).Append("s, 여유 ").Append(timeoutMargin).Append("s | ");
        Add(b, "전사", CloseupSeconds(warriorTiming)); Add(b, "마법사", CloseupSeconds(mageTiming));
        Add(b, "궁수", CloseupSeconds(archerTiming)); Add(b, "몬스터", EnemySeconds()); Add(b, "짧은", ShortSeconds());
        if (spotlights != null)
        {
            // 직접 전조는 초과 시 대기만 생략(계약 유지)하므로 정보로만. 광역은 초과 시 예약 안 함(즉시 처리).
            b.Append("| 직접 전조 ").Append(PrecastSeconds(1).ToString("0.00")).Append("s(예산 밖이면 대기만 생략, 정보) ");
            int maxGroup = battle != null ? Mathf.Max(1, battle.enemies.Count) : 3;
            Add(b, "광역전조x" + maxGroup, PrecastSeconds(maxGroup) + ShortSeconds());
        }
        return b.ToString();
    }
    void Add(System.Text.StringBuilder b, string label, float sec)
    {
        b.Append(label).Append(' ').Append(sec.ToString("0.00")).Append(FitsBudget(sec) ? "s OK  " : "s 초과  ");
    }

    // TimingReport의 "s 초과" 항목과 같은 판정을 bool로(문자열 검색에 의존하지 않음).
    public bool TimingOverBudget()
    {
        bool over = !FitsBudget(CloseupSeconds(warriorTiming)) || !FitsBudget(CloseupSeconds(mageTiming)) ||
            !FitsBudget(CloseupSeconds(archerTiming)) || !FitsBudget(EnemySeconds()) || !FitsBudget(ShortSeconds());
        if (spotlights != null)
        {
            int maxGroup = battle != null ? Mathf.Max(1, battle.enemies.Count) : 3;
            over |= !FitsBudget(PrecastSeconds(maxGroup) + ShortSeconds());
        }
        return over;
    }

    void OnValidate()
    {
        if (!TimingOverBudget()) return;
        string r = TimingReport();
        Debug.LogWarning("[Combat3D] 연출 타이밍이 상한을 넘습니다(해당 연출은 생략·즉시 처리): " + r, this);
    }

    JobAttackTiming Timing(CombatActor3D player)
    {
        switch ((CharacterClass)player.Kind)
        {
            case CharacterClass.Mage: return mageTiming;
            case CharacterClass.Archer: return archerTiming;
        }
        return warriorTiming;
    }

    Vector3 Lunge(CombatActor3D from, CombatActor3D to, float fraction)
    {
        Vector3 d = to.Home - from.Home;
        d.y = 0;
        float travel = Mathf.Max(0, Mathf.Min(d.magnitude * fraction, d.magnitude - minContactDistance));
        return d.sqrMagnitude > 1e-6f ? d.normalized * travel : Vector3.zero;
    }

    // 공격 소리: GameAudio가 있으면 직업/몬스터별 공격음, 없으면 기존 임시 휘두름(근접만).
    void AttackSfx(CombatActor3D attacker, bool melee)
    {
        if (GameAudio.HandlesCombat) GameAudio.Attack(attacker);
        else if (melee && impactEffects != null) impactEffects.PlaySwing();
    }

    // 시각 임팩트 1회: 피격 모션·번쩍임·임시 피해 숫자. 규칙 값은 건드리지 않는다.
    void Impact(CombatActor3D target, float damage, bool number)
    {
        if (target == null) return;
        target.PlayHit();
        GameAudio.Hit(target);
        target.Flash(hitFlash, hitFlashSeconds);
        if (number) SpawnNumber(target, Mathf.Max(0,damage));
    }

    // 타격 정지: 직접 설정한 값(appliedTimeScale)을 기억하고, 복구 때 현재 값이 그대로일 때만 되돌린다.
    // 그 사이 외부(일시정지 메뉴 등)가 timeScale을 바꿨으면 그 값을 존중하고 건드리지 않는다.
    float appliedTimeScale = -1f;
    IEnumerator HitStop(float duration = -1f)
    {
        float seconds = duration >= 0f ? duration : hitStopSeconds;
        if (seconds <= 0) yield break;
        if (Time.timeScale <= 0f) yield break; // 이미 외부 일시정지
        if (!timeScaleChanged) { savedTimeScale = Time.timeScale; timeScaleChanged = true; }
        appliedTimeScale = Mathf.Min(savedTimeScale, hitStopTimeScale);
        Time.timeScale = appliedTimeScale;
        yield return new WaitForSecondsRealtime(seconds);
        RestoreTimeScale();
    }

    void RestoreTimeScale()
    {
        if (!timeScaleChanged) return;
        if (Mathf.Approximately(Time.timeScale, appliedTimeScale)) Time.timeScale = savedTimeScale;
        timeScaleChanged = false;
        appliedTimeScale = -1f;
    }

    IEnumerator Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += Time.unscaledDeltaTime) yield return null;
    }

    bool Valid(CombatActor3D attacker, CombatActor3D target)
    {
        // 웨이브·소환으로 개체가 바뀌었으면 중단(Run 종료 시 RestoreAll, 미확정 카드는 복구).
        return world.IsAlive(attacker) && world.IsAlive(target);
    }

    bool SceneDirect { get { return world != null && world.SceneBased; } }
    // Scene 직접 출력에서 Canvas dim은 대상까지 어둡게 하므로(PM 기각) 배경 MPB dim을 쓰는 동안 0으로 고정.
    float DimAlpha { get { return SceneDirect ? (stageDim ? 0f : sceneDimAlpha) : dimAlpha; } }

    void SetDim(float alpha)
    {
        if (closeupDim == null) return;
        Color c = closeupDim.color; c.a = alpha;
        closeupDim.color = c;
        closeupDim.raycastTarget = false;
        if (closeupDim.gameObject.activeSelf != alpha > 0.001f) closeupDim.gameObject.SetActive(alpha > 0.001f);
    }

    // 피해 숫자: 화면 px 크기(numberPixelSize, Canvas scaleFactor 보정), 무기 제외 몸 bounds 머리 위 numberHeadGap px.
    // 머리 위가 상단 HUD 안전선(numberSafeViewport.yMax)을 넘으면 공격 반대쪽 어깨 옆으로. 반격·반사 숫자도 실제 피해 배우 위치.
    // 외곽선: 키워드(OUTLINE_ON) 머티리얼 복제를 쓰지 않는다 — Editor 비동기 셰이더 컴파일 동안 첫 프레임이 청록 대체 셰이더로
    // 그려지는 원인(P1 frame027, shadercompiler 로그 16:50 TMP Mobile SDF uKW=OUTLINE_ON)이었다. 같은 폰트·공유 머티리얼의
    // 검은 텍스트 4장을 뒤에 깔아 외곽선처럼 보이게 한다(새 셰이더 변형·복제 머티리얼 없음).
    Vector3? numberAwayFrom; // ImpactVisual이 넘기는 공격자 위치(어깨 옆 배치 방향)
    public int NumberMaterialCount { get { return 0; } } // 검증용: 숫자용 복제 머티리얼 없음(항상 0)
    static readonly Vector2[] ShadowOffsets = { new Vector2(-1, 0), new Vector2(1, 0), new Vector2(0, -1), new Vector2(0, 1) };
    const float NumberShadowPx = 2.5f;

    void SpawnNumber(CombatActor3D target, float damage)
    {
        Vector2 local;
        float unit;
        if (!NumberPlacement(target, numberAwayFrom, 0f, out local, out unit))
        {
            if (impactLayer == null) return;
            local = impactLayer.rect.center;
            var canvas = impactLayer.GetComponentInParent<Canvas>();
            unit = canvas != null ? Mathf.Max(.01f,canvas.scaleFactor) : 1f;
        }
        CreateNumber(damage.ToString("0.#"), local, unit, damageColor, damageNumberSeconds, target, numberAwayFrom);
    }

    // target이 있으면 FloatNumber가 매 프레임 대상 몸 위치로 다시 투영한다(줌·반동·줌아웃에도 대상에 붙어 있음).
    GameObject CreateNumber(string value, Vector2 local, float unit, Color color, float seconds, CombatActor3D target = null, Vector3? awayFrom = null)
    {
        float fontUnits = numberPixelSize / unit;
        GameObject go = new GameObject("DamageNumber", typeof(RectTransform));
        go.transform.SetParent(impactLayer, false);
        RectTransform rt = (RectTransform)go.transform;
        rt.sizeDelta = NumberBoxPx() / unit;
        rt.localPosition = new Vector3(local.x, local.y, 0);
        var texts = new List<TMPro.TextMeshProUGUI>();
        for (int i = 0; i < ShadowOffsets.Length; i++)
            texts.Add(NumberText(go.transform, value, fontUnits, ShadowOffsets[i] * (NumberShadowPx / unit), Color.black));
        texts.Add(NumberText(go.transform, value, fontUnits, Vector2.zero, color)); // 본 숫자는 마지막(맨 위)
        impactNumbers.Add(go);
        StartCoroutine(FloatNumber(go, texts, seconds, target, awayFrom));
        return go;
    }

    TMPro.TextMeshProUGUI NumberText(Transform parent, string value, float fontUnits, Vector2 offset, Color color)
    {
        GameObject g = new GameObject("t", typeof(RectTransform));
        g.transform.SetParent(parent, false);
        RectTransform r = (RectTransform)g.transform;
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = offset; r.offsetMax = offset;
        TMPro.TextMeshProUGUI t = g.AddComponent<TMPro.TextMeshProUGUI>();
        if (impactFont != null) t.font = impactFont;
        t.text = value;
        t.fontSize = fontUnits;
        t.fontStyle = TMPro.FontStyles.Bold;
        t.alignment = TMPro.TextAlignmentOptions.Center;
        t.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
        t.color = color;
        t.raycastTarget = false;
        return t;
    }

    Vector2 NumberBoxPx() { return new Vector2(numberPixelSize * 3.2f, numberPixelSize * 1.4f); }

    // 숫자 1개 정리(정상 종료·RestoreAll 공통). 숫자용 복제 머티리얼이 없으므로 GO만.
    void DisposeNumber(GameObject go)
    {
        impactNumbers.RemoveAll(x => x == null || x == go);
        if (go != null) Destroy(go);
    }

    // 배치 계산은 출력 영역 좌표(직접=카메라 픽셀, legacy=RawImage rect)에서 한다. unit = Canvas 단위 → 영역 단위.
    // riseNow: 떠오름 진행량(Canvas 단위). 가로는 대상 몸 중심에서 몸 폭 0.5(=반폭) 이내, 공격 반대쪽으로 치우침 → 다른 배우 쪽으로 넘어가지 않는다.
    bool NumberPlacement(CombatActor3D target, Vector3? awayFrom, float riseNow, out Vector2 local, out float unit)
    {
        local = Vector2.zero;
        unit = 1f;
        Camera cam = world.Camera;
        if (impactLayer == null || cam == null || target == null) return false;
        Rect area;
        Camera uiCam = null;
        if (SceneDirect)
        {
            area = cam.pixelRect;
            Canvas canvas = impactLayer.GetComponentInParent<Canvas>();
            Canvas root = canvas != null ? canvas.rootCanvas : null;
            unit = root != null && root.scaleFactor > 0f ? root.scaleFactor : 1f;
            uiCam = root != null && root.renderMode != RenderMode.ScreenSpaceOverlay ? root.worldCamera : null;
        }
        else
        {
            if (world.ViewRect == null) return false;
            area = world.ViewRect.rect;
        }
        float toArea = SceneDirect ? unit : 1f;            // Canvas 단위 → 영역 단위
        float pxToArea = SceneDirect ? 1f : 1f / Mathf.Max(0.01f, unit);
        Bounds bb = BodyBounds(target);
        Vector2 head, center, side;
        if (!ToArea(cam, area, new Vector3(bb.center.x, bb.max.y, bb.center.z), out head)) return false;
        if (!ToArea(cam, area, bb.center, out center)) return false;
        ToArea(cam, area, bb.center + cam.transform.right * HalfWidth(bb, Flat(cam.transform.right).normalized), out side);
        float halfBody = Mathf.Max(4f, Mathf.Abs(side.x - center.x));
        Vector2 box = NumberBoxPx() * pxToArea;
        float gap = numberHeadGap * pxToArea;
        float rise = Mathf.Max(0, numberFloat) * toArea;
        float safeTop = area.yMin + numberSafeViewport.yMax * area.height;

        float sign;
        Vector2 a;
        if (awayFrom.HasValue && ToArea(cam, area, awayFrom.Value, out a)) sign = center.x >= a.x ? 1f : -1f;
        else sign = center.x >= area.center.x ? 1f : -1f;

        Vector2 p = new Vector2(center.x + sign * halfBody * 0.5f, head.y + gap + box.y * 0.5f);
        if (p.y + box.y * 0.5f + rise > safeTop)
        {
            // 머리 위가 HUD 안전선을 넘으면 내려오되, 머리와 덜 겹치게 공격 반대쪽 반폭 끝으로
            p.y = safeTop - box.y * 0.5f - rise;
            p.x = center.x + sign * halfBody;
        }
        p.x = Mathf.Clamp(p.x, center.x - halfBody, center.x + halfBody);
        Vector2 clamped;
        ClampNumber(area, p, box, rise, out clamped);
        clamped.y += riseNow * toArea;
        if (SceneDirect) return RectTransformUtility.ScreenPointToLocalPointInRectangle(impactLayer, clamped, uiCam, out local);
        Vector3 w = impactLayer.InverseTransformPoint(world.ViewRect.TransformPoint(new Vector3(clamped.x, clamped.y, 0f)));
        local = new Vector2(w.x, w.y);
        return true;
    }

    bool ToArea(Camera cam, Rect area, Vector3 worldPoint, out Vector2 p)
    {
        p = Vector2.zero;
        Vector3 vp = cam.WorldToViewportPoint(worldPoint);
        if (vp.z <= 0f) return false;
        Rect pr = SceneDirect ? cam.pixelRect : area;
        p = new Vector2(pr.xMin + vp.x * pr.width, pr.yMin + vp.y * pr.height);
        return true;
    }

    // 상자(box, 영역 단위) 전체와 떠오름(rise)이 numberSafeViewport 안에 머물도록.
    void ClampNumber(Rect r, Vector2 pos, Vector2 box, float rise, out Vector2 clamped)
    {
        clamped = pos;
        Vector2 half = box * 0.5f;
        float x0 = r.xMin + numberSafeViewport.xMin * r.width + half.x;
        float x1 = r.xMin + numberSafeViewport.xMax * r.width - half.x;
        float y0 = r.yMin + numberSafeViewport.yMin * r.height + half.y;
        float y1 = r.yMin + numberSafeViewport.yMax * r.height - half.y - rise;
        clamped.x = x0 <= x1 ? Mathf.Clamp(pos.x, x0, x1) : (x0 + x1) * 0.5f;
        clamped.y = y0 <= y1 ? Mathf.Clamp(pos.y, y0, y1) : (y0 + y1) * 0.5f;
    }

    // 전투 시작 시 1회: 숫자 글리프(0-9 .)를 동적 아틀라스에 미리 넣는다(보이지 않는 숫자, warmup 시간 동안).
    bool numbersWarmed;
    void WarmNumbers()
    {
        if (numbersWarmed || impactLayer == null) return;
        numbersWarmed = true;
        CreateNumber("0123456789.", Vector2.zero, 1f, new Color(0, 0, 0, 0), CombatImpactEffects.WarmupSeconds);
    }

    IEnumerator FloatNumber(GameObject go, List<TMPro.TextMeshProUGUI> texts, float seconds, CombatActor3D target, Vector3? awayFrom)
    {
        Vector3 start = go.transform.localPosition;
        float[] baseAlpha = new float[texts.Count];
        for (int i = 0; i < texts.Count; i++) baseAlpha[i] = texts[i].color.a;
        for (float t = 0; t < seconds && go != null; t += Time.unscaledDeltaTime)
        {
            float k = t / seconds;
            float riseNow = numberFloat * Smooth(k / 0.3f);
            Vector2 local;
            float unit;
            // 매 프레임 대상 몸 위치로 재투영(카메라 줌아웃·반동을 따라감). 대상이 사라지면 마지막 위치 유지.
            if (target != null && world.IsAlive(target) && NumberPlacement(target, awayFrom, riseNow, out local, out unit))
                go.transform.localPosition = new Vector3(local.x, local.y, 0f);
            else if (target == null)
                go.transform.localPosition = start + new Vector3(0, riseNow, 0);
            float a = k < 0.8f ? 1f : 1f - (k - 0.8f) / 0.2f;
            for (int i = 0; i < texts.Count; i++)
                if (texts[i] != null) { Color c = texts[i].color; c.a = baseAlpha[i] * a; texts[i].color = c; }
            yield return null;
        }
        DisposeNumber(go);
    }

    // 화면 흔들림 전용 난수. UnityEngine.Random(규칙 RNG: 치명타·RandomTarget·소멸 등)의 순서를 바꾸지 않는다.
    readonly System.Random shakeRng = new System.Random();
    Vector2 ShakeOffset()
    {
        double a = shakeRng.NextDouble() * System.Math.PI * 2.0, r = System.Math.Sqrt(shakeRng.NextDouble());
        return new Vector2((float)(System.Math.Cos(a) * r), (float)(System.Math.Sin(a) * r));
    }

    static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3 - 2 * x); }
}
