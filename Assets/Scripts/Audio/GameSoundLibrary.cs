using UnityEngine;

// 한 상황에 쓸 소리 묶음. 클립이 여러 개면 매번 무작위로 고르되 같은 소리가 연달아 나오지 않게 한다.
// 한 가지 소리만 쓰고 싶으면 clips에 하나만 넣는다.
[System.Serializable]
public class SoundSet
{
    public AudioClip[] clips;
    [Range(0f, 1f)] public float volume = 1f;

    [System.NonSerialized] int last = -1;

    public bool HasClips { get { return clips != null && clips.Length > 0; } }

    public AudioClip Pick()
    {
        if (!HasClips) return null;
        if (clips.Length == 1) return clips[0];
        int i;
        if (last < 0 || last >= clips.Length) i = Random.Range(0, clips.Length);
        else
        {
            i = Random.Range(0, clips.Length - 1);
            if (i >= last) i++;
        }
        last = i;
        return clips[i];
    }
}

// 게임에서 쓰는 모든 BGM·효과음 연결표. Inspector에서 클립을 바꾸면 코드 수정 없이 소리가 바뀐다.
[CreateAssetMenu(menuName = "Audio/Game Sound Library", fileName = "GameSoundLibrary")]
public class GameSoundLibrary : ScriptableObject
{
    [Header("BGM")]
    public AudioClip titleBgm;
    public AudioClip mapBgm;
    public AudioClip battleBgm;
    public AudioClip shopBgm;
    public AudioClip encounterBgm;
    [Range(0f, 1f)] public float bgmVolume = 0.55f;

    [Header("무대")]
    public SoundSet curtainClose = new SoundSet();
    public SoundSet curtainOpen = new SoundSet();
    public SoundSet uiButton = new SoundSet();
    public SoundSet cardSelect = new SoundSet();
    public SoundSet stamp = new SoundSet();

    [Header("결과 (재생 중에는 BGM을 멈춘다)")]
    public SoundSet battleVictory = new SoundSet();
    public SoundSet battleDefeat = new SoundSet();
    public SoundSet gameClear = new SoundSet();

    [Header("전투 - 공격")]
    public SoundSet warriorAttack = new SoundSet();
    public SoundSet archerAttack = new SoundSet();
    public SoundSet mageAttack = new SoundSet();
    public SoundSet monsterAttack = new SoundSet();
    public SoundSet houndAttack = new SoundSet();

    [Header("전투 - 피격")]
    public SoundSet warriorHit = new SoundSet();
    public SoundSet archerHit = new SoundSet();
    public SoundSet mageHit = new SoundSet();
    public SoundSet monsterHit = new SoundSet();

    [Header("전투 - 카드·턴")]
    public SoundSet houndSummon = new SoundSet();
    public SoundSet cardDraw = new SoundSet();
    public SoundSet cardCast = new SoundSet();
    public SoundSet turnEnd = new SoundSet();
}
