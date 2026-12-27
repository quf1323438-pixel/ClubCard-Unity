using System.Collections.Generic;
using UnityEngine;

// 카드 시스템이 사용하는 체력/마나/대상을 현재 전투와 연결한다.
// 플레이어 현재 HP·방어·마나의 유일한 저장소다.
public class BattleContext : CardBattleContext
{
    public TurnManager turns;
    public List<CardTarget> enemies = new List<CardTarget>();
    public float maxHealth = 40f;
    public float playerHealth = 40f;
    public float playerBlock;
    public int playerMana;

    [Header("직업별 최대 체력 [임시: 기존 테스트값 40 유지]")]
    public float warriorMaxHealth = 40f;
    public float mageMaxHealth = 40f;
    public float archerMaxHealth = 40f;

    [Header("마나 [확정: 첫 턴 3, 턴마다 +1, 최대 8]")]
    public int startMana = 3;
    public int manaGrowth = 1;
    public int manaCap = 8;
    public int maxMana;

    [Header("첫 방(floor 0) 웨이브와 몬스터 테스트 수치")]
    public List<WaveSetup> firstBattleWaves = MonsterTestStats.DefaultFirstBattleWaves();
    public MonsterTestStats monsterStats = new MonsterTestStats();

    private CardTarget selectedTarget;

    public override float Health { get { return playerHealth; } set { playerHealth = Mathf.Clamp(value, 0, maxHealth); } }
    public override float MaxHealth { get { return maxHealth; } }
    public override float Block { get { return playerBlock; } set { playerBlock = Mathf.Max(0, value); } }
    public override int Mana { get { return playerMana; } set { playerMana = value; } }
    public override List<CardTarget> Targets { get { return enemies; } }
    public override CardTarget SelectedTarget { get { return selectedTarget; } set { selectedTarget = value; } }

    // 직업 선택 화면에서 표시용으로도 사용한다.
    public float GetMaxHealthFor(CharacterClass job)
    {
        switch (job)
        {
            case CharacterClass.Warrior: return warriorMaxHealth;
            case CharacterClass.Mage: return mageMaxHealth;
            case CharacterClass.Archer: return archerMaxHealth;
            default: return maxHealth;
        }
    }

    // 새 모험에서 직업이 정해질 때 호출. 최대 체력을 직업 값으로 바꾸고 가득 채운다.
    // HandManager.PrepareDeck(job)이 자동으로 부르므로 StageManager의 기존 순서도 그대로 동작한다.
    public void ApplyJob(CharacterClass job)
    {
        maxHealth = GetMaxHealthFor(job);
        ResetPlayer();
    }

    [Header("층별 전투 난이도")]
    public bool progressiveEncounters = true;
    [Range(0f,.2f)] public float healthGrowthPerFloor = .06f;
    [Range(0f,.1f)] public float damageGrowthPerFloor = .025f;
    public float bossHealthMultiplier = 2.6f;
    public float bossDamageMultiplier = 1.15f;
    [System.NonSerialized] public int encounterFloor;
    [System.NonSerialized] public bool bossEncounter;

    public WaveSetup ProgressionWave(int floor, bool bossRoom)
    {
        if (bossRoom) return new WaveSetup(MonsterKind.PairHand,MonsterKind.Clown,MonsterKind.SignHolder);
        if (floor <= 2) return new WaveSetup(MonsterKind.PairHand,MonsterKind.PairHand);
        if (floor <= 5) return floor%2==0 ? new WaveSetup(MonsterKind.PairHand,MonsterKind.Clown) : new WaveSetup(MonsterKind.PairHand,MonsterKind.PairHand,MonsterKind.SignHolder);
        if (floor <= 10) return new WaveSetup(MonsterKind.PairHand,MonsterKind.SignHolder,MonsterKind.Clown);
        return floor%2==0 ? new WaveSetup(MonsterKind.Clown,MonsterKind.PairHand,MonsterKind.Clown) : new WaveSetup(MonsterKind.Clown,MonsterKind.SignHolder,MonsterKind.Clown);
    }

    public MonsterTestStats EncounterStats(bool bossUnit)
    {
        var copy = JsonUtility.FromJson<MonsterTestStats>(JsonUtility.ToJson(monsterStats));
        float waveBonus = encounterFloor == 0 && turns != null ? turns.WaveIndex*.05f : 0f;
        float hp = 1f+Mathf.Max(0,encounterFloor)*healthGrowthPerFloor+waveBonus;
        float attack = 1f+Mathf.Max(0,encounterFloor)*damageGrowthPerFloor+waveBonus;
        copy.pairHandHealth=Mathf.Round(copy.pairHandHealth*hp);
        copy.signHolderHealth=Mathf.Round(copy.signHolderHealth*hp);
        copy.clownHealth=Mathf.Round(copy.clownHealth*hp*(bossUnit?bossHealthMultiplier:1));
        copy.pairTapDamage=Mathf.Round(copy.pairTapDamage*attack);
        copy.pairClapDamage=Mathf.Round(copy.pairClapDamage*attack);
        copy.pairSlapDamage=Mathf.Round(copy.pairSlapDamage*attack);
        copy.clownLightDamage=Mathf.Round(copy.clownLightDamage*attack*(bossUnit?bossDamageMultiplier:1));
        copy.clownHeavyDamage=Mathf.Round(copy.clownHeavyDamage*attack*(bossUnit?bossDamageMultiplier:1));
        copy.clownBlock=Mathf.Round(copy.clownBlock*attack);
        copy.signBlock=Mathf.Round(copy.signBlock*attack);
        copy.signAttackBonus=Mathf.Round(copy.signAttackBonus*attack);
        return copy;
    }

    void SetupEncounterEnemy(BattleMonster enemy, MonsterKind kind)
    {
        bool bossUnit=progressiveEncounters&&bossEncounter&&kind==MonsterKind.Clown;
        enemy.boss=bossUnit;
        enemy.SetupKind(kind,progressiveEncounters?EncounterStats(bossUnit):monsterStats);
        if(bossUnit)enemy.monsterName="극장장 · 박수 먹는 광대";
    }

    // 기존 연습 몬스터 3마리 그대로 전투를 준비한다. (첫 방이 아닌 전투)
    public void PrepareEnemies()
    {
        for (int i = 0; i < enemies.Count; i++)
        {
            BattleMonster enemy = enemies[i] as BattleMonster;
            if (enemy != null) enemy.SetupPractice();
        }
        SelectFirstAvailable();
        playerBlock = 0;
    }

    // 웨이브 구성대로 적 슬롯을 채운다. 남는 슬롯은 숨긴다. 플레이어 상태는 건드리지 않는다.
    public void PrepareWave(WaveSetup wave)
    {
        for (int i = 0; i < enemies.Count; i++)
        {
            BattleMonster enemy = enemies[i] as BattleMonster;
            if (enemy == null) continue;
            if (i < wave.monsters.Count) SetupEncounterEnemy(enemy, wave.monsters[i]);
            else enemy.HideSlot();
        }
        if (wave.monsters.Count > enemies.Count)
            Debug.LogWarning("웨이브 몬스터 수가 적 슬롯 수보다 많습니다: " + wave.monsters.Count + " > " + enemies.Count);
        SelectFirstAvailable();
    }

    // 팻말잡이 등장 유도. 비어 있거나 쓰러진 슬롯을 재사용한다. 슬롯이 없으면 null.
    public BattleMonster SummonMonster(MonsterKind kind)
    {
        for (int i = 0; i < enemies.Count; i++)
        {
            BattleMonster slot = enemies[i] as BattleMonster;
            if (slot == null || slot.Health > 0) continue;
            SetupEncounterEnemy(slot, kind);
            if (selectedTarget == null || !selectedTarget.IsAvailable()) selectedTarget = slot;
            return slot;
        }
        return null;
    }

    public bool AllEnemiesDead()
    {
        for (int i = 0; i < enemies.Count; i++)
            if (enemies[i] != null && enemies[i].Health > 0) return false;
        return true;
    }

    public void SelectFirstAvailable()
    {
        selectedTarget = null;
        for (int i = 0; i < enemies.Count && selectedTarget == null; i++)
            if (enemies[i] != null && enemies[i].IsAvailable()) selectedTarget = enemies[i];
    }

    // firstTurnOfStage: 전투 스테이지 첫 턴만 true. 다음 웨이브의 턴은 false.
    public void RefillMana(bool firstTurnOfStage)
    {
        maxMana = CombatRules.NextMaxMana(firstTurnOfStage, maxMana, startMana, manaGrowth, manaCap);
        playerMana = maxMana;
    }

    public void ResetPlayer()
    {
        playerHealth = maxHealth;
        playerBlock = 0;
        playerMana = 0;
        maxMana = 0;
    }

    public override void EndStage(bool receiveReward)
    {
        // 탈출 카드도 카드 정리가 끝난 뒤 턴 관리자에서 종료한다.
        turns.RequestEndBattle(receiveReward ? BattleResult.Victory : BattleResult.Escape);
    }
}
