using UnityEngine;

// 3D 전투 개체 하나의 표시만 담당한다. 전투 값은 읽지도 쓰지도 않는다.
// CombatWorldView가 생성·배치(home)하고, CombatPresentationDirector가 오프셋·모션·색만 바꾼다.
// 모델 프리팹 계약: 루트 원점=발, Generic Animator(자식), state Idle/Attack/Hit (없으면 생략).
public class CombatActor3D : MonoBehaviour
{
    public const string IdleState = "Idle";
    public const string AttackState = "Attack";
    public const string HitState = "Hit";

    // 개체 키: 같은 슬롯이라도 life/kind가 바뀌면 다른 개체.
    public int ActorId { get; private set; }
    public int Life { get; private set; }
    public int Kind { get; private set; }
    public bool IsPlayer { get { return ActorId == 0; } }

    public Transform HeadAnchor { get; private set; }
    public Transform FootAnchor { get; private set; }
    public Animator Animator { get; private set; }
    public float Height { get; private set; }
    // 분리 클립 타이밍(없으면 null). Director는 profile이 있으면 원본초 attackStart 대신 0과 profile 초를 쓴다.
    public CombatMotionProfile MotionProfile { get; private set; }
    public bool PosePaused { get; private set; }

    // 배치 기준점(월드). 연출 오프셋은 별도로 더한다.
    public Vector3 Home { get; set; }
    public Vector3 Offset { get; set; }

    // 마지막 Attack 이벤트 시각(unscaled). Director가 임팩트 대기에 쓴다.
    public int ImpactEventCount { get; private set; }

    Renderer[] renderers;
    MaterialPropertyBlock block;
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    Color tint = Color.white;
    float flashUntil;
    Color flashColor;
    int idleHash, attackHash, hitHash;
    bool hasIdle, hasAttack, hasHit;
    float returnIdleAt = -1;
    float pausedIdleRemain = -1; // 자세 유지 중 미뤄둔 Idle 복귀 잔여 시간

    // contractHeight: 표찰 HeadAnchor 높이(계약 2m). 프리팹 크기를 바꾸지 않는다(최종 Generated prefab 크기를 그대로 따른다).
    public void Init(int actorId, int life, int kind, float contractHeight = 2f)
    {
        ActorId = actorId; Life = life; Kind = kind;
        MotionProfile = GetComponentInChildren<CombatMotionProfile>(true);
        PosePaused = false; pausedIdleRemain = -1;
        Animator = GetComponentInChildren<Animator>(true);
        if (Animator != null)
        {
            Animator.applyRootMotion = false;
            idleHash = Animator.StringToHash(IdleState);
            attackHash = Animator.StringToHash(AttackState);
            hitHash = Animator.StringToHash(HitState);
            if (Animator.runtimeAnimatorController != null && Animator.isActiveAndEnabled)
            {
                hasIdle = Animator.HasState(0, idleHash);
                hasAttack = Animator.HasState(0, attackHash);
                hasHit = Animator.HasState(0, hitHash);
            }
            // AnimationEvent "AttackImpact"를 Animator 오브젝트에서 받는다(시각 임팩트 전용).
            CombatAnimationRelay relay = Animator.GetComponent<CombatAnimationRelay>();
            if (relay == null) relay = Animator.gameObject.AddComponent<CombatAnimationRelay>();
            relay.actor = this;
        }
        renderers = GetComponentsInChildren<Renderer>(true);
        // 스킨 메시 bounds를 실제 애니메이션 포즈로 매 프레임 갱신(클로즈업 프레이밍이 저장된 bind bounds에 속지 않게). 개체 수가 적어 비용 작음.
        for (int i = 0; i < renderers.Length; i++)
        {
            SkinnedMeshRenderer smr = renderers[i] as SkinnedMeshRenderer;
            if (smr != null) smr.updateWhenOffscreen = true;
        }
        block = new MaterialPropertyBlock();

        // HeadAnchor는 계약 높이로 고정. 실측 bounds는 진단 로그에만 쓰고 재정규화하지 않는다.
        Height = contractHeight;
        if (Animator != null && Animator.isActiveAndEnabled) Animator.Update(0f); // 첫 포즈 반영 후 측정
        float measured = MeasureHeight();
        if (measured > 0 && (measured < contractHeight * 0.5f || measured > contractHeight * 1.5f))
            Debug.LogWarning("[Combat3D] " + name + " 실측 높이 " + measured.ToString("0.###") + "m, 계약 " + contractHeight +
                "m와 차이. 런타임은 크기를 고치지 않음 → Generated prefab 정규화 확인 필요.");

        FootAnchor = MakeAnchor("FootAnchor", Vector3.zero);
        HeadAnchor = MakeAnchor("HeadAnchor", new Vector3(0, Height, 0));
        PlayIdle();
    }

    // 현재 포즈 렌더러 bounds 합집합(월드). 렌더러가 없으면 계약 높이 상자. 클로즈업 프레이밍용.
    public Bounds WorldBounds()
    {
        bool any = false;
        Bounds b = new Bounds(transform.position + Vector3.up * Height * 0.5f, new Vector3(Height * 0.5f, Height, Height * 0.5f));
        if (renderers != null)
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || r is ParticleSystemRenderer || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
        return b;
    }

    // 현재 포즈 렌더러 bounds 높이(루트 기준). 진단용.
    public float MeasureHeight()
    {
        if (renderers == null) return 0;
        bool any = false;
        Bounds b = new Bounds(transform.position, Vector3.zero);
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] == null || renderers[i] is ParticleSystemRenderer) continue;
            if (!any) { b = renderers[i].bounds; any = true; }
            else b.Encapsulate(renderers[i].bounds);
        }
        return any ? b.max.y - transform.position.y : 0;
    }

    Transform MakeAnchor(string name, Vector3 local)
    {
        Transform t = transform.Find(name);
        if (t == null) { t = new GameObject(name).transform; t.SetParent(transform, false); }
        t.localPosition = local;
        t.localRotation = Quaternion.identity;
        return t;
    }

    void LateUpdate()
    {
        transform.position = Home + Offset;
        if (returnIdleAt > 0 && Time.unscaledTime >= returnIdleAt) { returnIdleAt = -1; PlayIdle(); }
        ApplyColor();
    }

    // ── 모션: state 이름으로 재생. 없으면 생략(bindpose/현재 자세 유지) ──
    // startSeconds: 긴 원본 클립(플레이어 7~9초)에서 실제 공격 구간 시작점. PM 확인 전까지 Inspector 테스트값.
    public float PlayAttack(float startSeconds = 0f, float playbackRate = 1f)
    {
        float length = Play(hasAttack, attackHash, startSeconds);
        if (length > 0 && Animator != null)
        {
            Animator.speed = Mathf.Clamp(playbackRate, 0.1f, 8f);
            returnIdleAt = Time.unscaledTime + length / Animator.speed;
        }
        return length;
    }

    // Sample the authored contact/Hit pose, then freeze only this actor.
    // No gameplay event is invoked here: the Director still owns the one-time commit.
    public void HoldContactPose(bool hit, float fallbackHitPeak = 0.1f)
    {
        bool has = hit ? hasHit : hasAttack;
        if (Animator != null && has && Animator.isActiveAndEnabled && MotionProfile != null)
        {
            float seconds = hit ? (MotionProfile.hitPeakSeconds > 0f ? MotionProfile.hitPeakSeconds : fallbackHitPeak) : MotionProfile.SafeImpact;
            float duration = hit ? MotionProfile.hitDurationSeconds : MotionProfile.attackDurationSeconds;
            seconds = Mathf.Clamp(seconds, 0f, Mathf.Max(0f, duration - 1f / 60f));
            // Fixed-time sampling must use unit speed; otherwise Unity scales the seek by the accelerated preparation rate.
            Animator.speed = 1f;
            Animator.PlayInFixedTime(hit ? hitHash : attackHash, 0, seconds);
            Animator.Update(0f);
        }
        SetPosePaused(true);
        // Multi-hit attacks may sample an already paused actor again.
        if (Animator != null) Animator.speed = 0f;
    }
    public float PlayHit() { return Play(hasHit, hitHash, 0f); }

    float Play(bool has, int hash, float startSeconds)
    {
        if (Animator == null || !has || !Animator.isActiveAndEnabled) return 0;
        ClearPause();
        Animator.CrossFadeInFixedTime(hash, 0.05f, 0, Mathf.Max(0f, startSeconds));
        Animator.Update(0);
        float length = Mathf.Max(0.1f, CurrentLength() - Mathf.Max(0f, startSeconds));
        // 컨트롤러의 복귀 전환이 없어도 Idle로 돌아오게 한다.
        returnIdleAt = Time.unscaledTime + Mathf.Max(0.1f, length);
        return length;
    }

    float CurrentLength()
    {
        AnimatorClipInfo[] next = Animator.GetNextAnimatorClipInfo(0);
        if (next.Length > 0 && next[0].clip != null) return next[0].clip.length;
        AnimatorClipInfo[] cur = Animator.GetCurrentAnimatorClipInfo(0);
        return cur.Length > 0 && cur[0].clip != null ? cur[0].clip.length : 0.5f;
    }

    public void PlayIdle()
    {
        returnIdleAt = -1;
        ClearPause();
        if (Animator == null || !hasIdle || !Animator.isActiveAndEnabled) return;
        Animator.CrossFadeInFixedTime(idleHash, 0.08f, 0, 0f);
    }

    // 타격 자세 유지: 이 배우의 Animator만 멈춘다(전역 Time.timeScale과 무관). Idle 자동 복귀도 함께 미룬다.
    public void SetPosePaused(bool paused)
    {
        if (paused == PosePaused) return;
        PosePaused = paused;
        if (paused)
        {
            pausedIdleRemain = returnIdleAt > 0 ? Mathf.Max(0f, returnIdleAt - Time.unscaledTime) : -1;
            returnIdleAt = -1;
        }
        else
        {
            if (pausedIdleRemain >= 0) returnIdleAt = Time.unscaledTime + Mathf.Max(0.01f, pausedIdleRemain);
            pausedIdleRemain = -1;
        }
        if (Animator != null) Animator.speed = paused ? 0f : 1f;
    }

    // 원본 클립의 비행 발사체 메시(궁수 Arrow) 표시 끄기/복구. 클립이 m_Enabled를 매 프레임 쓰므로 enabled가 아닌 forceRenderingOff 사용(원본 커브 불변).
    public void SetSourceProjectileHidden(bool hidden)
    {
        if (renderers == null || MotionProfile == null || string.IsNullOrEmpty(MotionProfile.sourceProjectileRenderer)) return;
        for (int i = 0; i < renderers.Length; i++)
            if (renderers[i] != null && renderers[i].name == MotionProfile.sourceProjectileRenderer) renderers[i].forceRenderingOff = hidden;
    }

    void ClearPause()
    {
        PosePaused = false; pausedIdleRemain = -1;
        if (Animator != null) Animator.speed = 1f;
    }

    // ── 색: 어둡게(강조 외)·피격 번쩍임. URP Lit _BaseColor 가정 ──
    public void SetTint(Color color) { tint = color; }
    public void Flash(Color color, float seconds) { flashColor = color; flashUntil = Time.unscaledTime + seconds; }

    void ApplyColor()
    {
        if (renderers == null) return;
        Color c = Time.unscaledTime < flashUntil ? flashColor : tint;
        bool clear = c == Color.white;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer r = renderers[i];
            if (r == null) continue;
            if (clear) { if (r.HasPropertyBlock()) r.SetPropertyBlock(null); continue; }
            r.GetPropertyBlock(block);
            block.SetColor(BaseColorId, c);
            r.SetPropertyBlock(block);
        }
    }

    // 연출 상태를 모두 원래대로(위치 오프셋·색·Idle). 기존 무인수 호출 = 즉시 Idle 강제(계약 유지).
    public void ResetPresentation() { ResetPresentation(true); }

    // forceIdle=false: 오프셋·색·번쩍임·원본 발사체 숨김·Animator 속도/자세 유지를 복구하되,
    // 재생 중인 Attack/Hit의 남은 회수 동작과 Idle 자동 복귀 타이머(returnIdleAt)는 살린다(연출 정상 종료 직후 동작이 끊기지 않게).
    public void ResetPresentation(bool forceIdle)
    {
        Offset = Vector3.zero;
        tint = Color.white;
        flashUntil = 0;
        transform.position = Home;
        SetSourceProjectileHidden(false);
        if (forceIdle) PlayIdle(); // ClearPause 포함: Animator.speed=1, 자세 유지 해제
        else
        {
            // 자세 유지 중이었다면 미뤄둔 Idle 복귀 시간을 되살리고 속도 복구.
            if (PosePaused) SetPosePaused(false);
            else if (Animator != null) Animator.speed = 1f;
            // 타이머가 없는데 Idle이 아닌 state에 머무를 경우(예: 타이머 소실) 남은 길이 후 복귀하도록 보장.
            if (returnIdleAt < 0 && Animator != null && hasIdle && Animator.isActiveAndEnabled)
            {
                var info = Animator.GetCurrentAnimatorStateInfo(0);
                if (info.shortNameHash != idleHash && !Animator.IsInTransition(0))
                    returnIdleAt = Time.unscaledTime + Mathf.Max(0.05f, (1f - Mathf.Repeat(info.normalizedTime, 1f)) * info.length);
            }
        }
        ApplyColor();
    }

    internal void OnImpactEvent() { ImpactEventCount++; }
}
