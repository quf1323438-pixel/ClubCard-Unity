using System.Collections.Generic;
using UnityEngine;

// 대상 스포트라이트: 3D 전투 개체에 재사용 Spot Light를 비춘다. 전투 규칙은 읽기만 한다.
// 우선순위: 전환(커튼 진행 중 → 전부 끔) > 공격 큐(전조·공격) > 확정 선택(battle.SelectedTarget) > 기본(끔).
// 개체 키 = CombatActor3D.ActorId + Life. 같은 슬롯의 새 몬스터(life 변경)는 다른 키라 이전 조명이 이어지지 않는다.
// Light는 개체당 최대 1개: 선택과 공격이 겹쳐도 같은 Light의 목표 밝기만 바뀐다(이중 밝기·중복 tween 없음).
// 공기 중 빔: Light 1개당 CombatSpotlightBeam 1개(같은 풀 슬롯). 빔 alpha는 Light와 같은 fade·우선순위 강도에서 파생 → 별도 밝기 없음.
// 빔 메시 2개·재질 2개는 컨트롤러가 1벌만 만들고 개체별 값은 MaterialPropertyBlock.
public class CombatSpotlightController : MonoBehaviour
{
    public enum CueKind
    {
        Attack,      // 카드 공격 대상(직접·광역): 순차 점등 완료 후 공격
        Candidates,  // 010 광란: 실제 대상은 타격마다 기존 RandomTarget으로 정해진다 → 가능 대상군 표시(확정 대상 아님)
        EnemyAttack  // 몬스터 공격 windup 중 플레이어: 대기 없이 동시 점등
    }

    [Header("연결")]
    public CombatWorldView world;
    public BattleContext battle;
    public CombatPresentationDirector director;
    // 씬 저장 Light는 "풀 개체 + Edit 위치 참고(Gizmo)"일 뿐이다. Play 중 조준(위치·회전)·밝기·색·spotAngle·range·shadows·cullingMask는
    // 이 컨트롤러가 배우 anchor 기준으로 매 프레임 정한다(유일한 권위). 씬 Light Inspector에서 바꾼 그 값들은 Play에 적용되지 않는다.
    // 밝기/색/형태 조절은 이 컴포넌트의 값으로 한다. 해제·비활성 때 Light는 꺼지고 저장 위치·회전으로 돌아간다.
    [Tooltip("씬 저장 Spot Light 풀(설치 도구가 3개 연결). 하나라도 있으면 이것만 사용(런타임 Light 생성 없음). 비우면 기존 런타임 풀. " +
             "주의: Play 중 위치·회전·밝기·색·각도·range·shadows·cullingMask는 이 컨트롤러가 덮어쓴다 → 씬 Light의 그 값은 적용되지 않음")]
    public Light[] scenePool = new Light[0];
    [Tooltip("-1 = 자동(world.sceneRig.stageLayer → world.environment.stageLayer). Light cullingMask·빔 레이어")]
    public int stageLayerOverride = -1;

    [Header("켜기")]
    public bool spotlightsEnabled = true;
    public bool selectionSpot = true;
    public bool attackCues = true;
    public bool enemyAttackSpot = true;

    [Header("밝기 [테스트값, URP 비물리 강도]")]
    [Tooltip("확정 선택(은은하게)")] public float selectIntensity = 3f;
    [Tooltip("공격 대상 전조·공격 중")] public float attackIntensity = 6f;
    [Tooltip("010 가능 대상군(확정 아님). 공격보다 약하게")] public float candidateIntensity = 4.5f;
    [Tooltip("몬스터 공격 중 플레이어")] public float enemyAttackIntensity = 4f;
    [Tooltip("클로즈업 dim(Director)과 겹칠 때 곱. 배경 dim + 강한 spot으로 과대비가 되지 않게")]
    [Range(0.2f, 1f)] public float closeupScale = 0.75f;
    public Color selectColor = new Color(1f, 0.93f, 0.80f, 1f);
    public Color attackColor = new Color(1f, 0.88f, 0.72f, 1f);
    [Tooltip("010 가능 대상군. 색은 미색으로 통일하고 의미는 강도(candidateIntensity)·로그로 구분")]
    public Color candidateColor = new Color(1f, 0.92f, 0.78f, 1f);

    [Header("형태 [테스트값, m/도]")]
    [Tooltip("발 위 높이")] public float spotHeight = 4.5f;
    [Tooltip("기준 카메라 쪽으로 당기는 거리(정면 위에서 비춤)")] public float spotForward = 1.5f;
    [Tooltip("조준점: 발 위 높이")] public float aimHeight = 0.9f;
    [Tooltip("개체 반경에 더하는 여유(m). 바닥 원이 발 둘레를 덮도록")] public float radiusMargin = 0.35f;
    public float minRadius = 0.8f;
    [Range(0, 1)] public float innerAngleFraction = 0.55f;
    public float range = 12f;
    public bool castShadows = false;
    [Tooltip("동시 Light 상한(PM 확정 기본 3). URP 추가 라이트 개체당 4 이내. 넘으면 새 조명 생략(켜진 조명을 뺏지 않음)")]
    [Range(1, 8)] public int maxLights = 3;
    [Tooltip("실제 Light 밝기 배율(빔 alpha와 무관). 빔과 합쳐 과하면 낮춘다")]
    [Range(0f, 2f)] public float lightIntensityScale = 1f;

    [Header("공기 중 빔 [테스트값]")]
    public bool beamsEnabled = true;
    [Tooltip("Combat3D/SpotBeam. 비우면 Shader.Find(에디터만 보장). 빌드에서는 Inspector 연결 필요")]
    public Shader beamShader;
    [Tooltip("빔 색(따뜻한 미색/금색). Light 색과 곱한다")]
    public Color beamColor = new Color(1f, 0.92f, 0.74f, 1f);
    [Tooltip("공격 강도에서의 빔 최대 alpha. 선택 등 약한 단계는 밝기 비율의 제곱근만큼")]
    [Range(0f, 0.6f)] public float beamAlpha = 0.26f;
    [Tooltip("공격 강도에서의 바닥 고임 최대 alpha")]
    [Range(0f, 0.8f)] public float poolAlpha = 0.32f;
    [Tooltip("빔 위 끝: 발 위 높이(m). 카메라 화면 위쪽 밖/UI 뒤로 사라지게")] public float beamTopHeight = 3.8f;
    [Tooltip("빔 위 끝을 카메라 쪽으로 당기는 거리(m). 0 = 수직. 크면 빔이 배우 앞을 가로지른다")] public float beamTopForward = 0.25f;
    [Tooltip("위 반경 / 바닥 반경")] [Range(0.02f, 1f)] public float beamTopRatio = 0.08f;
    [Tooltip("바닥 빔 반경 = Light 바닥 원 반경 × 값")] [Range(0.3f, 2f)] public float beamRadiusScale = 1.1f;
    [Tooltip("바닥 고임 반경 = Light 바닥 원 반경 × 값")] [Range(0.3f, 2.5f)] public float poolRadiusScale = 1.15f;
    [Tooltip("측면 경계 부드러움(클수록 윤곽이 빨리 사라짐)")] [Range(0.2f, 6f)] public float beamSideFade = 1.6f;
    [Tooltip("위쪽 끝 페이드 길이(빔 길이 비율)")] [Range(0.01f, 1f)] public float beamTipFade = 0.25f;
    [Tooltip("바닥 닿는 곳 페이드 길이(빔 길이 비율)")] [Range(0.01f, 1f)] public float beamFloorFade = 0.2f;
    [Tooltip("바닥 고임 가장자리 부드러움(반경 비율)")] [Range(0.05f, 1f)] public float poolSoftEdge = 0.65f;
    [Tooltip("바닥 고임을 발 높이 위로 띄우는 거리(m). z-fighting 방지")] public float poolLift = 0.015f;

    [Header("시간 [테스트값, unscaled 초]")]
    public float selectFadeIn = 0.25f;
    public float selectFadeOut = 0.2f;
    public float cueFadeIn = 0.18f;
    [Tooltip("광역 순차 점등 간격")] public float cueStepInterval = 0.08f;
    [Tooltip("전조 전체 상한(대상 수가 많아도 이 이상 늘지 않게 간격을 줄인다)")] public float cueMaxSeconds = 0.45f;
    public float transitionFadeOut = 0.12f;

    class Spot
    {
        public Light light;
        public CombatSpotlightBeam beam;
        public CombatActor3D actor;
        public int actorId, life;
        public float current;     // 0..1 (목표 강도 비율)
        public float level;       // 최종 Light.intensity 목표(현재 상태에서)
        public float shown;       // 표시 중인 목표(선택→공격·클로즈업 배율 변화도 끊김 없이 따라감)
        public float fadeIn;
        public Color color;
        public bool inUse;
        public bool sceneOwned;   // 씬 저장 Light: 파괴하지 않고 저장 자세로 복귀
        public Vector3 homeLocalPos;
        public Quaternion homeLocalRot;
    }

    class Cue
    {
        public int token;
        public CueKind kind;
        public readonly List<int> ids = new List<int>();
        public readonly List<int> lives = new List<int>();
        public readonly List<float> starts = new List<float>();
        public float readyAt;
    }

    readonly List<Spot> pool = new List<Spot>();
    readonly List<Cue> cues = new List<Cue>();
    readonly Dictionary<long, float> want = new Dictionary<long, float>();
    readonly Dictionary<long, Color> wantColor = new Dictionary<long, Color>();
    readonly Dictionary<long, CombatActor3D> wantActor = new Dictionary<long, CombatActor3D>();
    readonly Dictionary<long, float> wantFade = new Dictionary<long, float>();
    int nextToken = 1;
    Transform poolRoot;           // 런타임 생성물(런타임 Light·빔)만. 씬 Light의 부모가 아니다.
    bool scenePoolBuilt;
    Mesh beamConeMesh, beamPoolMesh;
    Material beamConeMat, beamPoolMat;
    bool beamResourceFailed;

    public int PoolSize { get { return pool.Count; } }
    public int ActiveLightCount { get { int n = 0; for (int i = 0; i < pool.Count; i++) if (pool[i].inUse) n++; return n; } }
    public int ActiveCueCount { get { return cues.Count; } }
    public int ActiveBeamCount { get { int n = 0; for (int i = 0; i < pool.Count; i++) if (pool[i].beam != null && pool[i].beam.Visible) n++; return n; } }
    public int BeamCount { get { int n = 0; for (int i = 0; i < pool.Count; i++) if (pool[i].beam != null) n++; return n; } }
    // 공유 리소스 개수(진단: 누적 없음 확인용, 정상 0 또는 메시2+재질2).
    public int BeamResourceCount { get { return (beamConeMesh != null ? 1 : 0) + (beamPoolMesh != null ? 1 : 0) + (beamConeMat != null ? 1 : 0) + (beamPoolMat != null ? 1 : 0); } }
    public bool BeamShaderMissing { get { return beamResourceFailed; } }
    public bool TransitionHidden { get; private set; }
    public string SelectedKey { get; private set; } = "";
    public string LastCueLog { get; private set; } = "";

    bool Usable { get { return spotlightsEnabled && isActiveAndEnabled && world != null && world.isActiveAndEnabled; } }
    public bool UsesScenePool { get { return CountScenePool() > 0; } }

    int CountScenePool()
    {
        int n = 0;
        if (scenePool != null) for (int i = 0; i < scenePool.Length; i++) if (scenePool[i] != null) n++;
        return n;
    }

    // 무대 레이어: 수동 지정 > Scene Rig > 기존 Environment. 없으면 -1(cullingMask 변경 안 함).
    public int StageLayer
    {
        get
        {
            if (stageLayerOverride >= 0 && stageLayerOverride < 32) return stageLayerOverride;
            if (world != null && world.sceneRig != null) return world.sceneRig.stageLayer;
            if (world != null && world.environment != null) return world.environment.stageLayer;
            return -1;
        }
    }

    // 기준(복귀) 카메라 회전: Scene은 Rig Home, legacy는 WorldView 기준. 클로즈업 중에도 고정.
    Quaternion HomeRotation { get { return world.BaseWorldRotation; } }

    static long Key(int actorId, int life) { return ((long)actorId << 32) ^ (uint)life; }

    // ── 공격 큐 API (Director) ──
    // 전조 예상 길이: 마지막 대상 점등 시작 + fade-in. 대상 수가 많으면 간격을 줄여 cueMaxSeconds 이내.
    public float CueSeconds(int count)
    {
        if (count <= 0) return 0f;
        float fade = Mathf.Max(0f, cueFadeIn);
        float total = fade + Mathf.Max(0f, cueStepInterval) * (count - 1);
        return Mathf.Min(total, Mathf.Max(fade, cueMaxSeconds));
    }

    float StepFor(int count)
    {
        if (count <= 1) return 0f;
        float fade = Mathf.Max(0f, cueFadeIn);
        float span = Mathf.Max(0f, CueSeconds(count) - fade);
        return Mathf.Min(Mathf.Max(0f, cueStepInterval), span / (count - 1));
    }

    // targets: 전투 대상(BattleMonster). includePlayer: 플레이어 개체 추가(EnemyAttack). 반환 0 = 조명 불가(개체 없음/꺼짐).
    public int BeginCue(IList<CardTarget> targets, CueKind kind, bool includePlayer = false)
    {
        if (!Usable || (kind == CueKind.EnemyAttack ? !enemyAttackSpot : !attackCues)) return 0;
        List<CombatActor3D> actors = new List<CombatActor3D>();
        if (targets != null)
            for (int i = 0; i < targets.Count; i++)
            {
                CombatActor3D a = world.FindActor(targets[i]);
                if (a != null && !actors.Contains(a)) actors.Add(a);
            }
        if (includePlayer) { CombatActor3D p = world.PlayerActor(); if (p != null && !actors.Contains(p)) actors.Add(p); }
        if (actors.Count == 0) return 0;

        Cue cue = new Cue { token = nextToken++, kind = kind };
        if (nextToken <= 0) nextToken = 1;
        float now = Time.unscaledTime;
        float step = kind == CueKind.EnemyAttack ? 0f : StepFor(actors.Count);
        for (int i = 0; i < actors.Count; i++)
        {
            cue.ids.Add(actors[i].ActorId);
            cue.lives.Add(actors[i].Life);
            cue.starts.Add(now + step * i);
        }
        cue.readyAt = kind == CueKind.EnemyAttack ? now : now + CueSeconds(actors.Count);
        cues.Add(cue);
        LastCueLog = kind + " 큐 #" + cue.token + " 대상 " + actors.Count + ", 전조 " + (cue.readyAt - now).ToString("0.00") + "s";
        return cue.token;
    }

    // 순차 점등이 끝났는지. 토큰이 없거나(이미 해제) 전환 중이면 기다리지 않는다(true).
    public bool CueReady(int token)
    {
        Cue cue = FindCue(token);
        // 커튼 상태는 실시간 조회(LateUpdate 캐시는 1프레임 늦을 수 있음 → 전환 직후 예약이 전조 없이 통과하는 문제 방지).
        if (cue == null || CurtainTransition.IsBusyAny) return true;
        return Time.unscaledTime >= cue.readyAt;
    }

    public void EndCue(int token)
    {
        for (int i = cues.Count - 1; i >= 0; i--)
            if (cues[i].token == token) { cues.RemoveAt(i); LastCueLog += " → 해제 #" + token; }
    }

    public void EndAllCues() { cues.Clear(); }

    Cue FindCue(int token)
    {
        for (int i = 0; i < cues.Count; i++) if (cues[i].token == token) return cues[i];
        return null;
    }

    // ── 수명 ──
    void OnDisable()
    {
        cues.Clear();
        for (int i = 0; i < pool.Count; i++) Release(pool[i]);
        SelectedKey = "";
    }

    void OnDestroy()
    {
        for (int i = 0; i < pool.Count; i++)
        {
            // 씬 저장 Light는 파괴하지 않는다(Release에서 이미 끔·저장 자세 복귀).
            if (pool[i].light != null && !pool[i].sceneOwned) Destroy(pool[i].light.gameObject);
            if (pool[i].beam != null) Destroy(pool[i].beam.gameObject);
        }
        pool.Clear();
        if (poolRoot != null) Destroy(poolRoot.gameObject);
        DestroyBeamResource(beamConeMesh); DestroyBeamResource(beamPoolMesh);
        DestroyBeamResource(beamConeMat); DestroyBeamResource(beamPoolMat);
        beamConeMesh = null; beamPoolMesh = null; beamConeMat = null; beamPoolMat = null;
    }

    static void DestroyBeamResource(Object o) { if (o != null) Destroy(o); }

    // 빔 공유 메시·재질 1벌. 셰이더가 없으면 빔만 생략(Light는 그대로).
    bool EnsureBeamResources()
    {
        if (beamConeMat != null && beamPoolMat != null && beamConeMesh != null && beamPoolMesh != null) return true;
        if (beamResourceFailed) return false;
        Shader sh = beamShader != null ? beamShader : Shader.Find("Combat3D/SpotBeam");
        if (sh == null || !sh.isSupported)
        {
            beamResourceFailed = true;
            Debug.LogWarning("[Spotlight] Combat3D/SpotBeam 셰이더 없음/미지원 → 공기 중 빔 생략(Light만). Inspector beamShader 연결 필요");
            return false;
        }
        if (beamConeMesh == null) beamConeMesh = CombatSpotlightBeam.BuildConeMesh();
        if (beamPoolMesh == null) beamPoolMesh = CombatSpotlightBeam.BuildPoolMesh();
        if (beamConeMat == null) beamConeMat = CombatSpotlightBeam.BuildMaterial(sh, true);
        if (beamPoolMat == null) beamPoolMat = CombatSpotlightBeam.BuildMaterial(sh, false);
        return true;
    }

    void LateUpdate()
    {
        want.Clear(); wantColor.Clear(); wantActor.Clear(); wantFade.Clear();
        TransitionHidden = CurtainTransition.IsBusyAny; // 전환 > 공격 > 선택
        bool usable = Usable;
        if (usable && !TransitionHidden) Collect();

        float dt = Time.unscaledDeltaTime;
        // 1) 기존 Light: 계속 원하면 목표로, 아니면 꺼짐으로 fade.
        for (int i = 0; i < pool.Count; i++)
        {
            Spot s = pool[i];
            if (!s.inUse) continue;
            long k = Key(s.actorId, s.life);
            float target;
            bool alive = s.actor != null && world != null && world.IsAlive(s.actor);
            if (alive && want.TryGetValue(k, out target))
            {
                s.level = target; s.color = wantColor[k]; s.fadeIn = wantFade[k];
                s.current = Approach(s.current, 1f, dt, s.fadeIn);
                want.Remove(k);
            }
            else
            {
                float outTime = TransitionHidden ? transitionFadeOut : selectFadeOut;
                s.current = alive ? Approach(s.current, 0f, dt, outTime) : 0f;
                if (s.current <= 0.001f) { Release(s); continue; }
            }
            Apply(s);
        }
        // 2) 새로 원하는 개체: 풀에서 Light를 꺼내 0에서 fade-in.
        foreach (KeyValuePair<long, float> w in want)
        {
            Spot s = Acquire();
            if (s == null) break; // 상한: 이미 켜진 조명을 뺏지 않는다(공격 큐 대상은 보통 3 이하)
            CombatActor3D a = wantActor[w.Key];
            s.actor = a; s.actorId = a.ActorId; s.life = a.Life;
            s.level = w.Value; s.shown = w.Value; s.color = wantColor[w.Key]; s.fadeIn = wantFade[w.Key];
            s.current = Approach(0f, 1f, dt, s.fadeIn);
            Apply(s);
        }
    }

    // 원하는 조명 목록. 같은 개체는 높은 우선순위(공격 큐)만 남는다.
    void Collect()
    {
        float scale = director != null && director.InCloseup ? closeupScale : 1f;
        bool anyCue = false;
        float now = Time.unscaledTime;
        for (int c = 0; c < cues.Count; c++)
        {
            Cue cue = cues[c];
            for (int i = 0; i < cue.ids.Count; i++)
            {
                if (now < cue.starts[i]) { anyCue = true; continue; } // 순차 점등 대기(그 사이 선택 조명도 끈다)
                CombatActor3D a = FindLive(cue.ids[i], cue.lives[i]);
                if (a == null) continue; // 개체 생애 변경/소멸 → 조명 없음
                float level; Color color;
                switch (cue.kind)
                {
                    case CueKind.Candidates: level = candidateIntensity; color = candidateColor; break;
                    case CueKind.EnemyAttack: level = enemyAttackIntensity; color = attackColor; break;
                    default: level = attackIntensity; color = attackColor; break;
                }
                Want(a, level * scale, color, cueFadeIn);
            }
            anyCue = true;
        }
        // 선택은 공격 큐가 없을 때만(공격 > 선택). 큐 대상과 같은 개체면 위에서 이미 공격 밝기.
        SelectedKey = "";
        if (!selectionSpot || anyCue || battle == null) return;
        BattleMonster m = battle.SelectedTarget as BattleMonster;
        if (m == null || !m.IsAvailable()) return;
        CombatActor3D sel = world.FindActor(m);
        if (sel == null || sel.Life != m.life) return;
        SelectedKey = sel.ActorId + ":" + sel.Life;
        Want(sel, selectIntensity * scale, selectColor, selectFadeIn);
    }

    void Want(CombatActor3D a, float level, Color color, float fadeIn)
    {
        long k = Key(a.ActorId, a.Life);
        float old;
        if (want.TryGetValue(k, out old) && old >= level) return;
        want[k] = level; wantColor[k] = color; wantActor[k] = a; wantFade[k] = fadeIn;
    }

    CombatActor3D FindLive(int actorId, int life)
    {
        CombatActor3D found = null;
        if (world == null) return null;
        world.ForEachActor(a => { if (found == null && a.ActorId == actorId && a.Life == life && world.IsAlive(a)) found = a; });
        return found;
    }

    static float Approach(float from, float to, float dt, float seconds)
    {
        if (seconds <= 0.0001f) return to;
        return Mathf.MoveTowards(from, to, dt / seconds);
    }

    Spot Acquire()
    {
        EnsureScenePool();
        for (int i = 0; i < pool.Count; i++)
            if (!pool[i].inUse && pool[i].light != null) { pool[i].inUse = true; pool[i].current = 0; return pool[i]; }
        if (scenePoolBuilt) return null; // 씬 풀 사용 중: 런타임 Light를 추가로 만들지 않는다(상한 = 저장 개수)
        if (pool.Count >= Mathf.Max(1, maxLights)) return null;
        Transform root = RuntimeRoot();
        GameObject go = new GameObject("Spot_" + pool.Count);
        go.transform.SetParent(root, false);
        Light l = go.AddComponent<Light>();
        l.type = LightType.Spot;
        l.enabled = false;
        Spot s = new Spot { light = l, inUse = true };
        AttachBeam(s, pool.Count);
        pool.Add(s);
        return s;
    }

    Transform RuntimeRoot()
    {
        if (poolRoot == null)
        {
            poolRoot = new GameObject("Combat3D_Spotlights").transform;
            Transform parent = world != null && world.sceneRig != null ? world.sceneRig.transform
                : world != null && world.worldRoot != null ? world.worldRoot : transform;
            poolRoot.SetParent(parent, false);
        }
        return poolRoot;
    }

    void AttachBeam(Spot s, int index)
    {
        int layer = StageLayer;
        Transform root = RuntimeRoot();
        if (EnsureBeamResources())
            s.beam = CombatSpotlightBeam.Create(root, index, layer >= 0 ? layer : root.gameObject.layer, beamConeMesh, beamConeMat, beamPoolMesh, beamPoolMat);
    }

    // 씬 저장 Light 풀 1회 등록. 저장 위치·회전만 기억해 해제·비활성 때 되돌린다(Edit 배치 참고용). 그 밖의 Light 값은 Apply가 덮어쓴다. 빔은 런타임 생성.
    void EnsureScenePool()
    {
        if (scenePoolBuilt || CountScenePool() == 0) return;
        scenePoolBuilt = true;
        for (int i = 0; i < scenePool.Length; i++)
        {
            Light l = scenePool[i];
            if (l == null) continue;
            bool dup = false;
            for (int j = 0; j < pool.Count; j++) if (pool[j].light == l) dup = true;
            if (dup) continue;
            l.type = LightType.Spot;
            l.intensity = 0f;
            l.enabled = false;
            Spot s = new Spot { light = l, sceneOwned = true, homeLocalPos = l.transform.localPosition, homeLocalRot = l.transform.localRotation };
            AttachBeam(s, pool.Count);
            pool.Add(s);
        }
    }

    void Release(Spot s)
    {
        s.inUse = false;
        s.actor = null;
        s.current = 0;
        if (s.light != null)
        {
            s.light.intensity = 0; s.light.enabled = false;
            if (s.sceneOwned) s.light.transform.SetLocalPositionAndRotation(s.homeLocalPos, s.homeLocalRot);
        }
        if (s.beam != null) s.beam.Hide();
    }

    // 3D anchor 기준 배치. 조준 방향은 기준 카메라 회전(클로즈업 중에도 고정)으로 정면 위에서.
    void Apply(Spot s)
    {
        if (s.light == null || s.actor == null) return;
        // 실제 배우 anchor(발)를 매 프레임 추적: Scene 슬롯 이동·전진(Offset)·소환 위치가 그대로 반영된다.
        Transform foot = s.actor.FootAnchor != null ? s.actor.FootAnchor : s.actor.transform;
        Vector3 footPos = foot.position;
        Vector3 toCamera = -(HomeRotation * Vector3.forward);
        toCamera.y = 0;
        toCamera = toCamera.sqrMagnitude > 1e-6f ? toCamera.normalized : Vector3.back;
        Vector3 pos = footPos + Vector3.up * spotHeight + toCamera * spotForward;
        Vector3 aim = footPos + Vector3.up * aimHeight;
        s.light.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(aim - pos));

        // 발 높이 평면에서 개체 반경을 덮는 각. bounds는 현재 포즈 기준.
        Bounds b = s.actor.WorldBounds();
        float radius = Mathf.Max(minRadius, Mathf.Max(b.extents.x, b.extents.z) + radiusMargin);
        float dist = Vector3.Distance(pos, footPos);
        float angle = Mathf.Clamp(2f * Mathf.Atan2(radius, Mathf.Max(0.1f, dist)) * Mathf.Rad2Deg, 10f, 120f);
        s.light.spotAngle = angle;
        s.light.innerSpotAngle = angle * innerAngleFraction;
        s.light.range = Mathf.Max(range, dist + 2f);
        s.light.color = s.color;
        s.light.shadows = castShadows ? LightShadows.Soft : LightShadows.None;
        // 무대 레이어만 비춘다(Rig/Environment stageLayer 읽기만). Overlay UI·다른 레이어에는 영향 없음. 레이어 정보가 없으면 기본 유지.
        int layer = StageLayer;
        if (layer >= 0)
        {
            if (s.light.gameObject.layer != layer) s.light.gameObject.layer = layer;
            s.light.cullingMask = 1 << layer;
        }
        // 목표 밝기 변화(선택→공격, 클로즈업 배율)는 cueFadeIn 동안 부드럽게. on/off fade는 current가 맡는다.
        float rate = Mathf.Max(attackIntensity, 1f) / Mathf.Max(0.05f, cueFadeIn);
        s.shown = Mathf.MoveTowards(s.shown, s.level, rate * Time.unscaledDeltaTime);
        float k = s.current * s.current * (3f - 2f * s.current); // smooth
        s.light.intensity = s.shown * k * lightIntensityScale;
        s.light.enabled = s.light.intensity > 0.0001f;
        ApplyBeam(s, footPos, toCamera, radius, k);
    }

    // 빔: Light와 같은 fade(k)·우선순위 밝기(shown)에서 alpha 파생. 공격 강도 = 1, 선택 등은 비율의 제곱근(은은하지만 보이게).
    void ApplyBeam(Spot s, Vector3 footPos, Vector3 toCamera, float radius, float k)
    {
        if (s.beam == null) return;
        if (!beamsEnabled || k <= 0.0001f) { s.beam.Hide(); return; }
        int layer = StageLayer;
        if (layer >= 0) s.beam.SetLayer(layer);
        float strength = k * Mathf.Sqrt(Mathf.Clamp01(s.shown / Mathf.Max(0.01f, attackIntensity)));
        Color c = beamColor * s.color; c.a = 1f;
        Vector3 floor = footPos + Vector3.up * poolLift;
        Vector3 apex = footPos + Vector3.up * beamTopHeight + toCamera * beamTopForward;
        s.beam.Show(apex, floor, radius * beamRadiusScale, radius * poolRadiusScale, c,
            beamAlpha * strength, poolAlpha * strength, beamTopRatio, beamSideFade, beamTipFade, beamFloorFade, poolSoftEdge);
    }

#if UNITY_EDITOR
    // Editor 확인용: 저장 Light 풀 위치와 조준 방향(선택 시만). 런타임 동작과 무관.
    void OnDrawGizmosSelected()
    {
        if (scenePool == null) return;
        Gizmos.color = new Color(1f, 0.85f, 0.5f, 0.9f);
        for (int i = 0; i < scenePool.Length; i++)
        {
            Light l = scenePool[i];
            if (l == null) continue;
            Vector3 p = l.transform.position;
            Gizmos.DrawWireSphere(p, 0.15f);
            Gizmos.DrawLine(p, p + l.transform.forward * Mathf.Min(3f, l.range));
        }
    }
#endif
}
