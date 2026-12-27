using System.Collections.Generic;
using UnityEngine;

// 몬스터 종류. Practice는 기존 씬의 연습 몬스터 값(이름·체력·피해)을 그대로 쓴다.
public enum MonsterKind { Practice, PairHand, SignHolder, Clown }

// 한 웨이브에 등장할 몬스터 목록. Inspector에서 순서·종류를 바꿀 수 있다.
[System.Serializable]
public class WaveSetup
{
    public List<MonsterKind> monsters = new List<MonsterKind>();

    public WaveSetup() { }

    public WaveSetup(params MonsterKind[] kinds)
    {
        monsters.AddRange(kinds);
    }
}

// [임시] 기획 원문에 수치가 없는 몬스터 값. 선정 이유는 docs/COMBAT_TEST_SETTINGS.md 참고.
// [확정] 표시가 붙은 값만 Figma 원문 수치다.
[System.Serializable]
public class MonsterTestStats
{
    [Header("짝손이 [임시]")]
    public float pairHandHealth = 12;
    public float pairTapDamage = 2;      // 손끝 톡톡 한 타의 피해
    public int pairTapHits = 2;          // [확정] 손끝 톡톡은 2회 타격
    public float pairClapDamage = 4;     // 짝! 협공 때 한쪽이 주는 피해
    public float pairSlapDamage = 5;     // 혼자일 때 따귀 피해

    [Header("팻말잡이")]
    public float signHolderHealth = 15;  // [임시]
    public float signBlock = 4;          // [확정] 손을 들어주세요!
    public float signAttackBonus = 5;    // [확정] 관객 호응
    public int signSummonCount = 1;      // [임시] 등장 유도 한 번에 부르는 수

    [Header("박수 먹는 광대 [임시]")]
    public float clownHealth = 20;
    public float clownLightDamage = 4;   // 첫 박
    public float clownBlock = 6;         // 둘째 박 방어도
    public float clownHeavyDamage = 10;  // 셋째 박, 갈채!

    public static List<WaveSetup> DefaultFirstBattleWaves()
    {
        // [확정] 3차 기획 첫 전투 웨이브 구성 (Figma 329:7)
        List<WaveSetup> waves = new List<WaveSetup>();
        waves.Add(new WaveSetup(MonsterKind.PairHand, MonsterKind.PairHand));
        waves.Add(new WaveSetup(MonsterKind.PairHand, MonsterKind.PairHand, MonsterKind.SignHolder));
        waves.Add(new WaveSetup(MonsterKind.PairHand, MonsterKind.SignHolder, MonsterKind.Clown));
        return waves;
    }

    public static string GetName(MonsterKind kind)
    {
        switch (kind)
        {
            case MonsterKind.PairHand: return "짝손이";
            case MonsterKind.SignHolder: return "팻말잡이";
            case MonsterKind.Clown: return "박수 먹는 광대";
            default: return "연습 몬스터";
        }
    }
}
