using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// 게임 전체 BGM·효과음 담당. 씬에 하나만 둔다.
// - BGM: 현재 화면(타이틀/지도/전투/상점/조우)을 매 프레임 읽어 자동으로 바꾼다. 커튼이 닫힌 사이 화면이 바뀌므로 전환도 커튼 뒤에서 일어난다.
// - 커튼: CurtainTransition 단계를 읽어 닫힘/열림 소리를 낸다(커튼 코드는 수정하지 않음).
// - UI 버튼: 씬의 모든 Button에 클릭 소리를 자동으로 붙인다.
// - 나머지는 각 게임 스크립트가 정적 메서드(GameAudio.CardDraw() 등)를 부른다. 인스턴스가 없으면 아무 일도 하지 않는다.
public class GameAudio : MonoBehaviour
{
    public GameSoundLibrary library;
    [Range(0f, 1f)] public float masterVolume = 1f;
    [Range(0f, 1f)] public float sfxVolume = 0.9f;
    public float bgmFadeSeconds = 0.8f;
    [Tooltip("같은 소리 묶음이 이 시간 안에 다시 불리면 무시한다(광역 공격의 동시 피격 소리 겹침 방지).")]
    public float sameSoundGap = 0.05f;

    [Header("화면 상태 읽기 (비우면 자동으로 찾음)")]
    public FrontendController frontend;
    public StageManager stage;
    public TurnManager turns;

    static GameAudio instance;

    // 전투 연출(CombatImpactEffects)의 임시 효과음을 이 시스템이 대신 맡는지.
    public static bool HandlesCombat { get { return instance != null && instance.isActiveAndEnabled && instance.library != null; } }

    readonly AudioSource[] bgm = new AudioSource[2];
    int bgmIndex;
    AudioClip currentBgm;
    AudioSource jingle;
    AudioSource sfx;
    readonly Dictionary<SoundSet, float> lastPlayed = new Dictionary<SoundSet, float>();
    readonly HashSet<Button> hookedButtons = new HashSet<Button>();
    CurtainTransition.Phase lastPhase = CurtainTransition.Phase.Idle;
    int suppressUiClickFrame = -1;
    float nextButtonScan;

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Debug.LogWarning("[GameAudio] 둘 이상 있습니다. 먼저 켜진 것만 사용합니다: " + name);
            enabled = false;
            return;
        }
        instance = this;
        for (int i = 0; i < 2; i++)
        {
            bgm[i] = NewSource("BGM " + i);
            bgm[i].loop = true;
            bgm[i].volume = 0f;
        }
        jingle = NewSource("Jingle");
        sfx = NewSource("SFX");
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    void Start()
    {
        if (frontend == null) frontend = FindFirstObjectByType<FrontendController>(FindObjectsInactive.Include);
        if (stage == null) stage = FindFirstObjectByType<StageManager>(FindObjectsInactive.Include);
        if (turns == null) turns = FindFirstObjectByType<TurnManager>(FindObjectsInactive.Include);
        if (library == null) Debug.LogWarning("[GameAudio] Sound Library가 비어 있어 소리가 나지 않습니다.");
    }

    AudioSource NewSource(string label)
    {
        GameObject go = new GameObject(label);
        go.transform.SetParent(transform, false);
        AudioSource s = go.AddComponent<AudioSource>();
        s.playOnAwake = false;
        s.spatialBlend = 0f;
        return s;
    }

    void Update()
    {
        if (library == null) return;
        UpdateBgm();
        UpdateCurtain();
        if (Time.unscaledTime >= nextButtonScan)
        {
            nextButtonScan = Time.unscaledTime + 0.5f;
            HookButtons();
        }
    }

    // ── BGM ───────────────────────────────────────────────

    AudioClip DesiredBgm()
    {
        if (frontend != null && frontend.CurrentScreen != FrontendController.Screen.Map) return library.titleBgm;
        if (stage != null && stage.battleView != null && stage.battleView.activeInHierarchy)
        {
            // 전투가 끝나 결과 창이 떠 있는 동안은 결과 음악만 들리게 BGM을 비운다.
            if (turns != null && !turns.IsBattleRunning) return null;
            return library.battleBgm;
        }
        if (stage != null && stage.CurrentRoom != null)
        {
            if (stage.CurrentRoom.type == RoomType.Shop) return library.shopBgm;
            if (stage.CurrentRoom.type == RoomType.Encounter) return library.encounterBgm;
        }
        return library.mapBgm;
    }

    void UpdateBgm()
    {
        AudioClip want = DesiredBgm();
        if (want != currentBgm)
        {
            currentBgm = want;
            bgmIndex = 1 - bgmIndex;
            AudioSource next = bgm[bgmIndex];
            next.Stop();
            next.clip = want;
            next.volume = 0f;
            if (want != null) next.Play();
        }
        float step = Time.unscaledDeltaTime / Mathf.Max(0.01f, bgmFadeSeconds);
        float target = library.bgmVolume * masterVolume;
        for (int i = 0; i < 2; i++)
        {
            AudioSource s = bgm[i];
            bool active = i == bgmIndex && s.clip != null;
            // 백그라운드 로딩 중이던 클립은 Play가 무시될 수 있어, 로딩이 끝나면 다시 재생한다.
            if (active && !s.isPlaying && s.clip.loadState == AudioDataLoadState.Loaded) s.Play();
            s.volume = Mathf.MoveTowards(s.volume, active ? target : 0f, step * Mathf.Max(target, 0.01f));
            if (!active && s.isPlaying && s.volume <= 0f) s.Stop();
        }
        // 결과 음악이 남아 있는데 다음 화면 BGM이 시작되면 결과 음악을 걷어낸다.
        if (want != null && jingle.isPlaying)
        {
            jingle.volume = Mathf.MoveTowards(jingle.volume, 0f, step);
            if (jingle.volume <= 0f) jingle.Stop();
        }
    }

    void PlayJingle(SoundSet set)
    {
        if (set == null || !set.HasClips) return;
        jingle.Stop();
        jingle.clip = set.Pick();
        jingle.volume = set.volume * masterVolume;
        jingle.Play();
    }

    // ── 커튼 ──────────────────────────────────────────────

    void UpdateCurtain()
    {
        CurtainTransition.Phase phase = CurtainTransition.CurrentPhase;
        if (phase == lastPhase) return;
        if (phase == CurtainTransition.Phase.Closing) PlaySet(library.curtainClose);
        else if (phase == CurtainTransition.Phase.Opening) PlaySet(library.curtainOpen);
        lastPhase = phase;
    }

    // ── UI 버튼 ───────────────────────────────────────────

    void HookButtons()
    {
        Button[] buttons = FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < buttons.Length; i++)
        {
            Button b = buttons[i];
            if (b == null || hookedButtons.Contains(b)) continue;
            hookedButtons.Add(b);
            b.onClick.AddListener(OnUiClick);
        }
        hookedButtons.RemoveWhere(b => b == null);
    }

    void OnUiClick()
    {
        // 같은 클릭에서 카드 선택 소리 등 전용 소리가 이미 났으면 버튼 소리는 생략한다.
        if (suppressUiClickFrame == Time.frameCount) return;
        PlaySet(library.uiButton);
    }

    // ── 공통 재생 ─────────────────────────────────────────

    bool PlaySet(SoundSet set)
    {
        if (set == null || !set.HasClips) return false;
        float last;
        if (lastPlayed.TryGetValue(set, out last) && Time.unscaledTime - last < sameSoundGap) return false;
        AudioClip clip = set.Pick();
        if (clip == null) return false;
        lastPlayed[set] = Time.unscaledTime;
        sfx.PlayOneShot(clip, set.volume * sfxVolume * masterVolume);
        return true;
    }

    static GameSoundLibrary Lib { get { return HandlesCombat ? instance.library : null; } }

    static void Play(System.Func<GameSoundLibrary, SoundSet> pick)
    {
        GameSoundLibrary lib = Lib;
        if (lib != null) instance.PlaySet(pick(lib));
    }

    // ── 게임 스크립트용 API ───────────────────────────────

    public static void CardSelect()
    {
        if (Lib == null) return;
        instance.suppressUiClickFrame = Time.frameCount;
        Play(l => l.cardSelect);
    }

    public static void Stamp()
    {
        if (Lib == null) return;
        instance.suppressUiClickFrame = Time.frameCount;
        Play(l => l.stamp);
    }

    public static void PlayBattleResult(BattleResult result, bool gameClear)
    {
        GameSoundLibrary lib = Lib;
        if (lib == null) return;
        if (result == BattleResult.Defeat) instance.PlayJingle(lib.battleDefeat);
        else if (result == BattleResult.Victory) instance.PlayJingle(gameClear ? lib.gameClear : lib.battleVictory);
    }

    public static void CardDraw() { Play(l => l.cardDraw); }
    public static void CardCast() { Play(l => l.cardCast); }
    public static void TurnEnd() { Play(l => l.turnEnd); }
    public static void HoundSummon() { Play(l => l.houndSummon); }
    public static void HoundAttack() { Play(l => l.houndAttack); }

    public static void Attack(CombatActor3D actor)
    {
        if (actor == null) return;
        if (!actor.IsPlayer) { Play(l => l.monsterAttack); return; }
        switch ((CharacterClass)actor.Kind)
        {
            case CharacterClass.Archer: Play(l => l.archerAttack); break;
            case CharacterClass.Mage: Play(l => l.mageAttack); break;
            default: Play(l => l.warriorAttack); break;
        }
    }

    public static void Hit(CombatActor3D actor)
    {
        if (actor == null) return;
        if (!actor.IsPlayer) { Play(l => l.monsterHit); return; }
        switch ((CharacterClass)actor.Kind)
        {
            case CharacterClass.Archer: Play(l => l.archerHit); break;
            case CharacterClass.Mage: Play(l => l.mageHit); break;
            default: Play(l => l.warriorHit); break;
        }
    }
}
