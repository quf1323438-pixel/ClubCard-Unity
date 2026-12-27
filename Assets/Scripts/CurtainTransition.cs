using System.Collections;
using UnityEngine;
using UnityEngine.UI;

// 장면 전환 커튼: 닫힘 → (완전히 가린 상태에서) swap 정확히 1회 → 배치 대기 → 열림.
// - 전역 활성 root(BattleView/Frontend root 밖)에 둔다. 전환 중 이 오브젝트가 꺼지면 즉시 복구한다.
// - 실제 장면 교체는 각 소유자(StageManager/TurnManager/FrontendController)의 기존 Core 메서드를 swap으로 넘겨 1회 위임한다.
// - 인스턴스가 없거나 꺼져 있거나 GlobalDisable이면 swap을 즉시 동기 실행한다(기존 동작·동기 회귀 검사 유지).
// - 연출 수치는 Inspector 시험값이다(Figma 원문 미확인). 아트는 Alembic(.abc) 미지원으로 기존 2D 커튼 이미지 fallback.
public sealed class CurtainTransition : MonoBehaviour
{
    public enum Phase { Idle, Closing, Swapping, Settling, Opening }

    // ── 공유 API (조명/HandManager 게이트용) ─────────────────────
    // 동기 회귀 검사 전용. true면 Request가 swap을 즉시 실행한다. 검사 후 false로 되돌릴 것.
    public static bool GlobalDisable;
    public static bool IsBusyAny { get { return active != null && active.busy; } }
    public static bool IsFullyClosed { get { return IsBusyAny && (active.phase == Phase.Swapping || active.phase == Phase.Settling); } }
    public static Phase CurrentPhase { get { return active != null ? active.phase : Phase.Idle; } }
    // 수락된 전환마다 1 증가(동기 실행 포함). 조명 등은 전환 전후 세대 비교로 오래된 상태를 버린다.
    public static int Generation { get; private set; }
    // true: 전환 시작(입력 잠금·조명 숨김), false: 열림 완료/복구(선택 상태 재검증).
    public static event System.Action<bool> BusyChanged;

    public static bool IsBusy(Object owner)
    {
        return IsBusyAny && owner != null && ReferenceEquals(active.owner, owner);
    }

    // swap은 완전히 닫힌 뒤 정확히 1회. finished(swapRan)는 전환당 정확히 1회(swap이 버려지면 false).
    // 반환 false = 거절(다른 전환 진행 중, swap 없음). 거절 시 아무것도 바뀌지 않으므로 호출자는 다음에 다시 요청하면 된다.
    public static bool Request(Object owner, System.Action swap, System.Action<bool> finished = null, string label = null)
    {
        if (swap == null) return false;
        // 이미 닫힌 커튼 뒤의 swap 안에서 부른 중첩 요청: 같은 가림 구간에서 바로 실행한다(이중 커튼 없음).
        bool nested = active != null && active.inSwap;
        if (!nested && IsBusyAny)
        {
            if (active.logRejections) Debug.Log("[Curtain] 전환 중이라 거절: " + label + " (진행 중: " + active.label + ")");
            return false;
        }
        if (nested || GlobalDisable || active == null || !active.isActiveAndEnabled)
        {
            Generation++;
            bool ran = InvokeSafe(swap, label);
            if (finished != null) InvokeFinished(finished, ran, label);
            return true;
        }
        active.Begin(owner, swap, finished, label);
        return true;
    }

    // owner 소유 전환만 취소한다. swap 전: swap을 버리고 바로 연다. swap 중/후: swap은 건드리지 않는다(재진입 안전).
    public static bool Cancel(Object owner, string reason)
    {
        if (!IsBusy(owner)) return false;
        return active.CancelOwn(reason);
    }

    // ── 진단(검증용, PM 비동기 ON 검사) ─────────────────────────
    public static int SwapCount { get; private set; }
    public static int CompletedCount { get; private set; }
    public static int DroppedCount { get; private set; }
    public static int ForcedRecoveryCount { get; private set; }
    public static string LastLabel { get; private set; }
    public static string LastRecoveryReason { get; private set; }

    [Header("커튼 아트 (Alembic 미지원 fallback: 기존 2D 커튼 이미지)")]
    public RectTransform visualRoot;      // 꺼지면 아무것도 그리지 않음
    public RectTransform curtainLeft;     // 화면 왼쪽 밖 → 중앙
    public RectTransform curtainRight;    // 화면 오른쪽 밖 → 중앙
    public Graphic backing;               // 커튼 뒤 불투명 가림(이미지 투명 픽셀로 교체가 비치지 않게). raycast 켬
    public CanvasGroup inputBlocker;      // 전환 중 뒤쪽 UI 입력 차단

    [Header("시험값 (기획 미확정)")]
    [Range(0.4f, 0.7f)] public float panelWidth = 0.56f;   // 화면 폭 대비 한쪽 커튼 폭. 0.5 초과분이 중앙 겹침
    public float closeSeconds = 0.45f;
    public float holdClosedSeconds = 0.1f;                 // swap 전 닫힌 상태 유지
    [Range(1, 4)] public int settleFrames = 2;              // swap 뒤 생성/배치/레이아웃 대기 프레임
    public float settleSeconds = 0.05f;                    // 프레임 대기 뒤 추가 최소 대기
    public float openSeconds = 0.5f;
    public AnimationCurve ease = AnimationCurve.EaseInOut(0, 0, 1, 1);
    [Range(0, 1)] public float backingMaxAlpha = 1f;
    [Tooltip("전환 전체 상한(unscaled 초). 넘으면 강제 열림·잠금 해제.")]
    public float maxTransitionSeconds = 6f;
    public bool logRejections = false;

    static CurtainTransition active;

    Phase phase = Phase.Idle;
    bool busy;
    bool inSwap;
    bool swapRan;
    bool finishedCalled;
    bool cancelled;   // 이 전환에서 Cancel이 이미 처리됨(중복 Cancel 무시)
    bool dropped;     // 이 전환의 DroppedCount를 이미 셌음(진단 1회)
    Object owner;
    System.Action swap;
    System.Action<bool> finished;
    string label;
    int generation;
    float deadline;
    float closedAmount;
    Coroutine routine;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        // Enter Play Mode 옵션으로 도메인 리로드가 꺼져도 이전 Play의 상태가 남지 않게. GlobalDisable은 검사 측이 관리한다.
        active = null;
        BusyChanged = null;
        Generation = SwapCount = CompletedCount = DroppedCount = ForcedRecoveryCount = 0;
        LastLabel = LastRecoveryReason = null;
    }

    void OnEnable()
    {
        if (active != null && active != this)
            Debug.LogWarning("[Curtain] CurtainTransition이 둘 이상입니다. 마지막으로 켜진 것만 사용합니다: " + name);
        active = this;
        ApplyClosed(0f);
        SetBlocking(false);
    }

    void OnDisable()
    {
        // 전환 중 root가 꺼지거나 씬이 내려가도 화면이 닫힌 채/입력 잠긴 채 남지 않게.
        if (busy) ForceRecover("CurtainTransition 비활성");
        if (active == this) active = null;
    }

    void Update()
    {
        if (busy && Time.unscaledTime > deadline) ForceRecover("timeout " + maxTransitionSeconds + "s");
    }

    void Begin(Object newOwner, System.Action newSwap, System.Action<bool> newFinished, string newLabel)
    {
        Generation++;
        generation = Generation;
        owner = newOwner;
        swap = newSwap;
        finished = newFinished;
        label = newLabel;
        LastLabel = newLabel;
        swapRan = finishedCalled = inSwap = cancelled = dropped = false;
        busy = true;
        deadline = Time.unscaledTime + Mathf.Max(1f, maxTransitionSeconds);
        SetBlocking(true);
        // 닫히는 동안 옛 공격이 늦게 타격을 확정하지 않도록 기존 연출을 먼저 안전 취소한다(PM 정책).
        // 타격 전 예약 = 무소모 복구, 타격 후 = 화면만 복구. Director 공개 API만 사용(Director 파일 수정 없음).
        try { CombatPresentationDirector.CancelAll(); }
        catch (System.Exception e) { Debug.LogException(e); }
        SetPhase(Phase.Closing);
        RaiseBusy(true);
        // BusyChanged 구독자가 같은 프레임에 Cancel(swap=null, 열기 코루틴 시작)/비활성을 했으면 본 흐름을 시작하지 않는다.
        if (busy && generation == Generation && swap != null && routine == null) routine = StartCoroutine(Run(generation));
    }

    IEnumerator Run(int gen)
    {
        yield return Animate(closedAmount, 1f, closeSeconds, gen);
        if (!Alive(gen)) yield break;
        ApplyClosed(1f);
        if (holdClosedSeconds > 0f) yield return WaitUnscaled(holdClosedSeconds);
        if (!Alive(gen)) yield break;

        // 완전히 닫힌 상태에서만 교체한다. swapRan을 먼저 세워 재진입(Cancel/OnDisable)이 다시 실행하지 못하게.
        SetPhase(Phase.Swapping);
        System.Action action = swap;
        swap = null;
        if (action != null && owner != null)
        {
            swapRan = true;
            SwapCount++;
            inSwap = true;
            InvokeSafe(action, label);
            inSwap = false;
        }
        else if (action != null) MarkDropped(); // owner 파괴: 교체 대상이 없다
        if (!Alive(gen)) yield break;

        SetPhase(Phase.Settling);
        for (int i = 0; i < settleFrames; i++) yield return null;
        if (settleSeconds > 0f) yield return WaitUnscaled(settleSeconds);
        if (!Alive(gen)) yield break;

        SetPhase(Phase.Opening);
        yield return Animate(1f, 0f, openSeconds, gen);
        if (!Alive(gen)) yield break;
        CompletedCount++;
        Finish();
    }

    bool CancelOwn(string reason)
    {
        // 자기 swap 내부(예: StartNextWave→EndBattle→CancelBattle)나 이미 교체된 뒤: 교체는 유지하고 정상 열림을 계속한다.
        // 이미 취소된 전환(완료 콜백 안의 재귀 Cancel 등)도 다시 처리하지 않는다.
        if (inSwap || swapRan || cancelled) return false;
        cancelled = true;
        Debug.Log("[Curtain] 교체 전 취소: " + label + " / " + reason);
        MarkDropped();
        swap = null;
        if (routine != null) StopCoroutine(routine);
        routine = null;
        int gen = generation;
        SetPhase(Phase.Opening);
        if (!isActiveAndEnabled) { Finish(); return true; } // Finish가 상태 정리 후 콜백까지 처리
        // 닫히던 위치에서 바로 연다. 열림 코루틴을 먼저 세운 뒤 소유자에게 알린다(잠금 복구).
        // 이 시점엔 아직 busy라 콜백 안의 새 Request는 거절되고, 재귀 Cancel은 cancelled로 무시된다.
        routine = StartCoroutine(OpenAfterCancel(gen));
        CallFinished();
        return true;
    }

    IEnumerator OpenAfterCancel(int gen)
    {
        yield return Animate(closedAmount, 0f, openSeconds * Mathf.Max(0.2f, closedAmount), gen);
        if (Alive(gen)) Finish();
    }

    void ForceRecover(string reason)
    {
        Debug.LogWarning("[Curtain] 강제 복구: " + label + " / " + reason + " (phase " + phase + ", swap " + (swapRan ? "실행됨" : "미실행") + ")");
        ForcedRecoveryCount++;
        LastRecoveryReason = reason;
        if (routine != null) StopCoroutine(routine);
        routine = null;
        if (!swapRan) MarkDropped(); // 이미 취소로 센 전환이면 dropped 플래그로 중복 없음
        swap = null;
        inSwap = false;
        Finish();
    }

    void MarkDropped()
    {
        if (dropped) return;
        dropped = true;
        DroppedCount++;
    }

    // 1) 이 전환의 상태를 모두 정리(Idle) → 2) 소유자 완료 콜백 → 3) 콜백이 새 전환을 시작하지 않았을 때만 BusyChanged(false).
    // 콜백 안에서 새 Request가 시작돼도 그 전환의 owner/finished/routine/busy를 덮어쓰지 않는다.
    void Finish()
    {
        int endedGeneration = generation;
        bool ran = swapRan;
        string endedLabel = label;
        System.Action<bool> callback = finishedCalled ? null : finished;
        finishedCalled = true;

        routine = null;
        swap = null;
        owner = null;
        finished = null;
        inSwap = false;
        busy = false;
        SetPhase(Phase.Idle);
        ApplyClosed(0f); // busy=false 뒤에 불러야 visualRoot도 꺼진다
        SetBlocking(false);

        if (callback != null) InvokeFinished(callback, ran, endedLabel);
        if (!busy && generation == endedGeneration) RaiseBusy(false);
    }

    void CallFinished()
    {
        if (finishedCalled) return;
        finishedCalled = true;
        System.Action<bool> callback = finished;
        finished = null;
        if (callback != null) InvokeFinished(callback, swapRan, label);
    }

    bool Alive(int gen)
    {
        return busy && gen == generation;
    }

    IEnumerator Animate(float from, float to, float seconds, int gen)
    {
        if (seconds <= 0f) { ApplyClosed(to); yield break; }
        float t = 0f;
        while (t < 1f)
        {
            if (!Alive(gen)) yield break;
            t = Mathf.Min(1f, t + Time.unscaledDeltaTime / seconds);
            ApplyClosed(Mathf.Lerp(from, to, ease != null ? ease.Evaluate(t) : t));
            yield return null;
        }
    }

    static IEnumerator WaitUnscaled(float seconds)
    {
        float end = Time.unscaledTime + seconds;
        while (Time.unscaledTime < end) yield return null;
    }

    // 0=완전히 열림(화면 밖), 1=완전히 닫힘(중앙 겹침). 앵커만 움직이므로 해상도와 무관하다.
    void ApplyClosed(float amount)
    {
        closedAmount = Mathf.Clamp01(amount);
        if (visualRoot != null && visualRoot.gameObject.activeSelf != (closedAmount > 0f || busy))
            visualRoot.gameObject.SetActive(closedAmount > 0f || busy);
        float w = panelWidth;
        float slide = w * closedAmount;
        if (curtainLeft != null) SetAnchorsX(curtainLeft, slide - w, slide);
        if (curtainRight != null) SetAnchorsX(curtainRight, 1f - slide, 1f - slide + w);
        if (backing != null)
        {
            Color c = backing.color;
            c.a = backingMaxAlpha * closedAmount;
            backing.color = c;
        }
    }

    static void SetAnchorsX(RectTransform rect, float min, float max)
    {
        rect.anchorMin = new Vector2(min, 0f);
        rect.anchorMax = new Vector2(max, 1f);
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }

    void SetBlocking(bool on)
    {
        if (inputBlocker == null) return;
        inputBlocker.blocksRaycasts = on;
        inputBlocker.interactable = on;
    }

    void SetPhase(Phase next)
    {
        phase = next;
    }

    static void RaiseBusy(bool value)
    {
        System.Action<bool> handler = BusyChanged;
        if (handler == null) return;
        try { handler(value); }
        catch (System.Exception e) { Debug.LogException(e); }
    }

    static bool InvokeSafe(System.Action action, string what)
    {
        try { action(); }
        catch (System.Exception e)
        {
            // 교체 중 예외도 커튼은 연다. 부분 교체일 수 있으므로 다시 실행하지 않는다(swapRan=true로 보고).
            Debug.LogError("[Curtain] 교체 중 예외: " + what);
            Debug.LogException(e);
        }
        return true;
    }

    static void InvokeFinished(System.Action<bool> callback, bool ran, string what)
    {
        try { callback(ran); }
        catch (System.Exception e)
        {
            Debug.LogError("[Curtain] 완료 콜백 예외: " + what);
            Debug.LogException(e);
        }
    }
}
