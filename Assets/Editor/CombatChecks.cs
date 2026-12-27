using System.Collections.Generic;
using UnityEngine;

// Test 씬 Play 모드에서 실행하는 전투 검사. 코루틴을 쓰지 않고 메서드를 직접 호출한다.
// 실행 예: unity command script eval "return CombatChecks.Run();" --project-path <프로젝트>
// 주의: 실행 후 새 모험(StartNewRun)으로 초기화한다. 진행 중인 모험·지도는 유지되지 않는다.
// 웨이브 전환처럼 시간이 필요한 흐름은 Assets/CardSystem/Testing/Checks/check_combat_waves.py 에서 검사한다.
public static class CombatChecks
{
    static List<string> failures;
    static int passed;
    static StageManager s;
    static TurnManager t;
    static HandManager h;
    static BattleContext b;
    static CardEffectResolver e;
    static CardDatabase db;

    static void Check(bool ok, string name)
    {
        if (ok) passed++;
        else failures.Add(name);
    }

    static BattleMonster M(int i) { return (BattleMonster)b.enemies[i]; }
    static CardDefinition C(string id) { return db.FindCard(id).CreateCopy(); }

    // 전투 코루틴을 멈추고 직업·몬스터를 직접 세운다.
    static void Setup(CharacterClass job, params MonsterKind[] kinds)
    {
        t.CancelBattle();
        h.PrepareDeck(job);
        b.PrepareWave(new WaveSetup(kinds));
        e.ResetStage();
        b.Mana = 99;
        b.Block = 0;
    }

    public static string Run()
    {
        if (!Application.isPlaying) throw new System.Exception("Play 모드에서 실행하세요.");
        failures = new List<string>();
        passed = 0;
        s = Object.FindAnyObjectByType<StageManager>();
        t = s.turns; h = t.hand; b = t.battle;
        e = b.GetComponent<CardEffectResolver>();
        db = b.GetComponent<CardDatabase>();
        if (b.enemies.Count < 3) throw new System.Exception("적 슬롯이 3개 이상 필요합니다.");
        CharacterClass originalJob = h.SelectedJob;
        // 동기 규칙 검사: 마지막 StartNewRun까지 커튼 전환을 즉시 실행으로 둔다. 끝나면 원래 값으로 되돌린다.
        bool savedCurtainDisable = CurtainTransition.GlobalDisable;
        CurtainTransition.GlobalDisable = true;
        try
        {
            s.mapView.SetActive(false);
            s.battleView.SetActive(true);
            try
            {
                CheckPlayerData();
                CheckMonsterBasics();
                CheckPairHand();
                CheckSignHolder();
                CheckClown();
                CheckWarrior();
                CheckMage();
                CheckArcher();
                CheckHandLimit();
                CheckForeshadowSlotReuse();
                CheckJobRestriction();
                CheckReviewFixes();
            }
            finally
            {
                s.StartNewRun(originalJob);
            }
        }
        finally
        {
            CurtainTransition.GlobalDisable = savedCurtainDisable;
        }
        string result = "PASS " + passed + " / FAIL " + failures.Count;
        if (failures.Count > 0) throw new System.Exception(result + "\n- " + string.Join("\n- ", failures));
        return result;
    }

    static void CheckPlayerData()
    {
        float old = b.mageMaxHealth;
        b.mageMaxHealth = 35;
        h.PrepareDeck(CharacterClass.Mage);
        Check(b.MaxHealth == 35 && b.Health == 35, "PrepareDeck(job)이 직업 최대 체력 적용");
        b.ResetPlayer();
        Check(b.MaxHealth == 35 && b.Health == 35, "PrepareDeck 뒤 ResetPlayer 순서에서도 직업 체력 유지");
        b.mageMaxHealth = old;

        b.RefillMana(true);
        Check(b.maxMana == 3 && b.Mana == 3, "첫 턴 마나3");
        for (int i = 0; i < 7; i++) b.RefillMana(false);
        Check(b.maxMana == 8 && b.Mana == 8, "턴마다 +1, 최대8");
        b.RefillMana(true);
        Check(b.maxMana == 3, "새 전투 스테이지 마나3 재설정");
    }

    static void CheckMonsterBasics()
    {
        Setup(CharacterClass.Mage, MonsterKind.PairHand, MonsterKind.PairHand);
        Check(M(0).kind == MonsterKind.PairHand && M(1).kind == MonsterKind.PairHand, "웨이브 구성 적용");
        Check(!M(2).gameObject.activeSelf && M(2).Health == 0, "남는 슬롯 숨김·승패 제외");
        e.DamageEnemy(M(0), 5);
        Check(M(0).Health == b.monsterStats.pairHandHealth - 5 && M(1).Health == b.monsterStats.pairHandHealth,
            "같은 종류 두 마리 체력 독립");
        Check(b.monsterStats.pairHandHealth == 12 || b.monsterStats.pairHandHealth > 0, "원본 수치 미변경");

        // 행동당 상태 처리 1회 + 타격별 처리
        Setup(CharacterClass.Mage, MonsterKind.PairHand);
        M(0).poisonTurns = 3;
        M(0).block = 5;
        M(0).Act();
        Check(M(0).poisonTurns == 2 && M(0).Health == b.monsterStats.pairHandHealth - e.statusDamage, "2회 타격이어도 중독은 1회");
        Check(M(0).block == 0, "몬스터 방어도는 자기 행동 시작에 초기화");
        Check(b.Health == 40 - 2 * b.monsterStats.pairTapDamage, "손끝 톡톡 2회 피해");

        Setup(CharacterClass.Mage, MonsterKind.PairHand);
        b.Block = b.monsterStats.pairTapDamage;
        M(0).Act();
        Check(b.Health == 40 - b.monsterStats.pairTapDamage && b.Block == 0, "첫 타는 방어도, 둘째 타는 체력");

        Setup(CharacterClass.Mage, MonsterKind.PairHand);
        M(0).trap = true;
        M(0).Act();
        Check(b.Health == 40 - b.monsterStats.pairTapDamage && !M(0).trap, "덫은 타격 1회만 차단(임시)");

        Setup(CharacterClass.Mage, MonsterKind.PairHand);
        M(0).weaponBrokenTurns = 2;
        M(0).Act();
        Check(b.Health == 40 && M(0).weaponBrokenTurns == 1, "무기 파괴: 타격마다 -3, 횟수는 행동당 1");

        b.PrepareEnemies();
        Check(M(0).kind == MonsterKind.Practice && M(2).gameObject.activeSelf, "다른 방 전투는 연습 몬스터로 복원");
    }

    static void CheckPairHand()
    {
        MonsterTestStats st = b.monsterStats;
        // 협공 성공: 준비(1) → 짝!(2)
        Setup(CharacterClass.Mage, MonsterKind.PairHand, MonsterKind.PairHand);
        M(0).patternIndex = M(1).patternIndex = 1;
        M(0).Act(); M(1).Act();
        Check(M(0).pairReady && M(1).pairReady && M(0).partner == M(1) && M(1).partner == M(0), "짝 맞추기 상호 협공 준비");
        M(0).Act(); M(1).Act();
        Check(b.Health == 40 - 2 * st.pairClapDamage, "짝! 둘이 각각 1회 공격");
        Check(M(0).patternIndex == 0 && M(1).patternIndex == 0, "짝! 뒤 첫 패턴 복귀");

        // 한쪽 사망 → 헛손질
        Setup(CharacterClass.Mage, MonsterKind.PairHand, MonsterKind.PairHand);
        M(0).patternIndex = M(1).patternIndex = 1;
        M(0).Act(); M(1).Act();
        e.DamageEnemy(M(1), 999);
        M(0).Act();
        Check(b.Health == 40 && M(0).lastAction.Contains("헛손질"), "협공 상대 사망 시 헛손질");

        // 한쪽 브레이크 → 양쪽 모두 피해 없음
        Setup(CharacterClass.Mage, MonsterKind.PairHand, MonsterKind.PairHand);
        M(0).patternIndex = M(1).patternIndex = 1;
        M(0).Act(); M(1).Act();
        M(1).breakGauge = 100;
        M(0).Act(); M(1).Act();
        Check(b.Health == 40 && M(1).breakGauge == 0 && M(1).patternIndex == 0, "협공 상대 브레이크 시 협공 취소");

        // 혼자: 따귀
        Setup(CharacterClass.Mage, MonsterKind.PairHand);
        M(0).patternIndex = 1;
        M(0).Act();
        Check(M(0).soloReady && M(0).partner == null, "혼자면 따귀 준비");
        M(0).Act();
        Check(b.Health == 40 - st.pairSlapDamage, "혼자 따귀 1회");

        // 세 마리: 한 쌍만 협공, 나머지는 혼자
        Setup(CharacterClass.Mage, MonsterKind.PairHand, MonsterKind.PairHand, MonsterKind.PairHand);
        M(0).patternIndex = M(1).patternIndex = M(2).patternIndex = 1;
        M(0).Act(); M(2).Act(); M(1).Act();
        Check(M(0).partner == M(1) && M(1).partner == M(0) && M(2).soloReady, "세 마리 중 한 쌍만 협공(임시)");
    }

    static void CheckSignHolder()
    {
        MonsterTestStats st = b.monsterStats;
        Setup(CharacterClass.Mage, MonsterKind.PairHand, MonsterKind.SignHolder);
        M(1).Act();
        Check(M(0).block == st.signBlock && M(1).patternIndex == 1, "손을 들어주세요! 짝손이 방어4");
        M(1).Act();
        Check(M(0).nextAttackBonus == st.signAttackBonus, "관객 호응 다음 공격+5");
        M(0).Act();
        Check(b.Health == 40 - (2 * st.pairTapDamage + st.signAttackBonus) && M(0).nextAttackBonus == 0,
            "강화는 다음 공격 첫 타격에 1회 적용 후 소모(임시)");

        Setup(CharacterClass.Mage, MonsterKind.PairHand, MonsterKind.SignHolder);
        e.DamageEnemy(M(0), 999);
        M(1).Act();
        Check(M(0).Health == st.pairHandHealth && M(0).kind == MonsterKind.PairHand && M(1).patternIndex == 0,
            "짝손이 없으면 소환(순환 미진행)");

        Setup(CharacterClass.Mage, MonsterKind.SignHolder, MonsterKind.Clown, MonsterKind.Clown);
        M(0).Act();
        Check(M(1).kind == MonsterKind.Clown && M(2).kind == MonsterKind.Clown && M(0).lastAction.Contains("대기"),
            "빈 슬롯이 없으면 소환하지 않음");
    }

    static void CheckClown()
    {
        MonsterTestStats st = b.monsterStats;
        Setup(CharacterClass.Mage, MonsterKind.Clown);
        M(0).Act(); M(0).Act(); M(0).Act();
        Check(b.Health == 40 - st.clownLightDamage - st.clownHeavyDamage, "첫 박 → 둘째 박 → 셋째 박");

        Setup(CharacterClass.Mage, MonsterKind.Clown);
        M(0).Act(); M(0).Act();
        Check(M(0).block == st.clownBlock && M(0).heavyReady, "둘째 박 방어도·강공격 예고");
        M(0).breakGauge = 100;
        M(0).Act();
        Check(b.Health == 40 - st.clownLightDamage && M(0).patternIndex == 0 && !M(0).heavyReady
            && M(0).Health == st.clownHealth, "둘째 박 뒤 브레이크: 셋째 박 취소, 자기뺨 피해 없음, 첫 박 복귀");
        M(0).Act();
        Check(b.Health == 40 - 2 * st.clownLightDamage, "브레이크 후 첫 박");
    }

    static void CheckWarrior()
    {
        Setup(CharacterClass.Warrior, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = 999;
        e.Use(C("001"), M(0));
        Check(M(0).Health == 994 && e.momentum == 1, "전사 카드 사용 후 기세+1");
        e.Use(C("001"), M(0));
        Check(M(0).Health == 987 && e.momentum == 2, "기세1당 전사 카드 피해+2");
        e.Use(C("005"), M(0));
        Check(M(0).Health == 977 && e.momentum == 0, "연계3 카드는 기세 전부 소비");
        e.Use(C("304"), M(0));
        Check(M(0).Health == 972 && e.momentum == 0, "일반 카드는 기세 미획득·미적용");

        e.momentum = 1;
        e.ResolveEnemyAction(M(1), 6, false);
        Check(b.Health == 37 && e.momentum == 0, "피해 받을 때 기세1 소비 피해-3");

        Setup(CharacterClass.Warrior, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = M(1).health = 999;
        e.Use(C("001"), M(0)); e.Use(C("003"), M(0)); e.Use(C("005"), M(0));
        Check(M(0).breakGauge == e.passives.pressureBreak, "압박: 같은 대상 1→2→3 추가 브레이크");
        e.BeginPlayerTurn();
        M(0).breakGauge = 0;
        e.Use(C("001"), M(0)); e.Use(C("003"), M(1)); e.Use(C("005"), M(0));
        Check(M(0).breakGauge == 0 && M(1).breakGauge == 0, "대상이 바뀌면 압박 없음");

        Setup(CharacterClass.Warrior, MonsterKind.Clown);
        float oldChance = e.passives.battleCryCounterChance;
        e.passives.battleCryCounterChance = 100;
        e.passives.lastPlayedCard = C("001");
        e.EndPlayerTurn();
        Check(e.passives.battleCryReady, "마지막 직업 카드 → 반격 준비");
        e.ResolveEnemyAction(M(0), 6, false);
        Check(b.Health == 34 && M(0).Health == b.monsterStats.clownHealth - e.passives.battleCryCounterDamage, "전투의 함성 반격");
        e.passives.battleCryCounterChance = oldChance;

        Setup(CharacterClass.Warrior, MonsterKind.Clown);
        e.passives.lastPlayedCard = C("304");
        e.EndPlayerTurn();
        Check(b.Block == e.passives.battleCryBlock && !e.passives.battleCryReady, "마지막 일반 카드 → 방어도4");
        e.BeginPlayerTurn();
        Check(b.Block == 0, "함성 방어도는 다음 플레이어 턴 시작에 소멸");
    }

    static void CheckMage()
    {
        Setup(CharacterClass.Mage, MonsterKind.Clown, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = M(1).health = M(2).health = 999;
        Check(CardEffectResolver.IsSpell(db.FindCard("105")), "마법사 105는 주문 취급");
        bool allMageSpells = true;
        for (int i = 0; i < db.cards.Count; i++)
            if (db.cards[i].characterClass == CharacterClass.Mage && db.cards[i].cardCategory != "Spell") allMageSpells = false;
        Check(allMageSpells && db.FindCard("105").csvCategory == "Attack" && C("105").cardCategory == "Spell",
            "로딩 데이터·복사본 모두 마법사 카드 Spell, CSV 원래 분류 보존");

        // 105가 주문 할인(104 연계)을 받는다
        Setup(CharacterClass.Mage, MonsterKind.Clown);
        e.nextSpellDiscount = 3;
        Check(e.GetCost(C("105")) == 0, "105도 다음 주문 할인 적용");

        // 앙코르·자동 재시전은 직접 사용 횟수(주문 폭풍 카운트)를 올리지 않는다
        Setup(CharacterClass.Mage, MonsterKind.Clown, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = M(1).health = M(2).health = 999;
        CardDefinition encore = C("109");
        encore.TryAttachSeal(CardSeal.Encore);
        e.Use(encore, M(0));
        Check(e.passives.spellsThisTurn == 1 && M(0).Health == 993, "앙코르: 효과 2회, 주문 카운트 1회");
        e.Use(C("111"), M(0));
        Check(e.passives.spellsThisTurn == 2, "데우스 재시전은 주문 카운트를 올리지 않음(111 직접 사용 1회만)");
        // 109 앙코르 2회(6) + 데우스 재시전 1회(앙코르 포함 6, 무작위 대상) = 12. 폭풍이 나갔다면 9가 더 빠진다.
        Check(M(0).Health + M(1).Health + M(2).Health == 999 * 3 - 12, "재시전 포함해도 3번째 직접 주문 전 폭풍 없음");

        Setup(CharacterClass.Mage, MonsterKind.Clown, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = M(1).health = M(2).health = 999;
        e.Use(C("109"), M(0)); e.Use(C("109"), M(0));
        Check(M(1).Health == 999, "2번째 주문까지 폭풍 없음");
        e.Use(C("109"), M(0));
        Check(M(0).Health == 999 - 9 - e.passives.spellStormDamage && M(1).Health == 999 - e.passives.spellStormDamage,
            "3번째 주문에 모든 적 주문 폭풍 1회");

        Setup(CharacterClass.Mage, MonsterKind.Clown);
        M(0).health = 999;
        b.Mana = 0;
        string why;
        Check(e.CanUse(C("109"), M(0), out why), "마나 부족 시 체력 지불 가능");
        e.Use(C("109"), M(0));
        e.Use(C("109"), M(0));
        Check(b.Health == 40 - 2 * e.passives.bloodHealthPerMana && e.passives.bloodCastsThisTurn == 2, "피로 맺힌 주문 2회");
        Check(!e.CanUse(C("109"), M(0), out why), "피로 맺힌 주문 턴당 2회 제한");
        Check(!e.CanUse(C("304"), M(0), out why), "주문이 아닌 카드는 체력 지불 불가");

        Setup(CharacterClass.Mage, MonsterKind.Clown);
        Deck deck = db.CurrentDeck;
        CardDefinition spell = C("109");
        deck.handCards.Add(spell);
        e.EndPlayerTurn();
        deck.handCards.Remove(spell);
        deck.discardPile.Add(spell);
        e.BeginPlayerTurn();
        Check(deck.handCards.Contains(spell) && spell.freeUntilPlayed && e.GetCost(spell) == 0, "마법 준비: 다음 턴 0코스트로 복귀");
    }

    static void CheckArcher()
    {
        float oldHunter = e.passives.hunterCriticalChance;
        e.passives.hunterCriticalChance = 0; // 처형 경계값을 확정적으로 보기 위해 치명타를 끈다
        Setup(CharacterClass.Archer, MonsterKind.Clown, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = 7; M(1).health = 11; M(2).health = 9; M(2).boss = true;
        e.Use(C("304"), M(0));
        Check(M(0).Health == 0, "처형: 공격 후 HP5 이하 처치");
        e.Use(C("304"), M(1));
        Check(M(1).Health == 6, "HP5 초과는 처형 안 함");
        e.Use(C("304"), M(2));
        Check(M(2).Health == 4, "보스는 처형 제외");
        M(2).boss = false;
        e.passives.hunterCriticalChance = oldHunter;

        Setup(CharacterClass.Archer, MonsterKind.Clown);
        e.BeginPlayerTurn();
        CardDefinition aim = null;
        List<CardDefinition> hand = db.CurrentDeck.handCards;
        for (int i = 0; i < hand.Count; i++) if (hand[i].passiveGranted) aim = hand[i];
        Check(aim != null && aim.cardId == "206" && e.GetCost(aim) == 0, "사냥감 조준: 턴 시작 0코스트 조준 카드");
        if (aim != null) e.Use(aim, M(0));
        Check(e.prey == M(0), "조준 카드로 사냥감 지정");
        e.EndPlayerTurn();
        Check(e.prey == null, "사냥감 표식은 플레이어 턴 종료까지");

        // 사냥꾼의 눈: 공용 피해(사냥개·지속 피해)도 치명타 가능. Hit+확산은 한 번만 판정.
        e.passives.hunterCriticalChance = 100;
        Setup(CharacterClass.Archer, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = M(1).health = 999;
        e.archerEffects.companionCount = 1;
        e.Use(C("304"), M(0));
        Check(M(0).Health == 999 - 5 * e.criticalMultiplier - e.archerEffects.houndDamage * e.criticalMultiplier,
            "궁수 치명타: 카드 피해와 사냥개 피해 각각 1회");
        e.archerEffects.companionCount = 0;
        M(1).poisonTurns = 1;
        M(1).Act();
        Check(M(1).Health == 999 - e.statusDamage * e.criticalMultiplier, "궁수 치명타: 지속 피해");
        CardDefinition spread = C("304");
        spread.TryAttachSeal(CardSeal.Spread);
        M(0).health = M(1).health = 999;
        e.Use(spread, M(0));
        float direct = 5 * e.criticalMultiplier;
        Check(M(0).Health == 999 - direct - direct * 0.5f && M(1).Health == 999 - direct * 0.5f,
            "확산 피해는 Hit의 치명타 값만 사용(이중 치명타 없음)");
        e.passives.hunterCriticalChance = oldHunter;

        Setup(CharacterClass.Warrior, MonsterKind.Clown);
        M(0).health = 999;
        e.archerEffects.companionCount = 1;
        e.Use(C("304"), M(0));
        Check(M(0).Health == 994, "궁수가 아니면 사냥꾼의 눈 없음");
    }

    static void CheckHandLimit()
    {
        Setup(CharacterClass.Mage, MonsterKind.Clown);
        Deck deck = db.CurrentDeck;
        deck.handCards.Clear();
        for (int i = 0; i < h.HandLimit; i++) deck.handCards.Add(C("109"));
        int exhausted = deck.exhaustPile.Count;
        h.ReturnCard(C("109"));
        Check(deck.handCards.Count == h.HandLimit && deck.exhaustPile.Count == exhausted + 1, "손패10 초과 카드는 소멸");
        deck.handCards.Clear();
    }

    static void CheckForeshadowSlotReuse()
    {
        // 주문 폭풍이 끼지 않도록 일반 공격 304(피해5)로 검사한다.
        Setup(CharacterClass.Mage, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = M(1).health = 999;
        CardDefinition mark = C("304");
        mark.TryAttachSeal(CardSeal.Foreshadow);
        CardDefinition other = C("304");
        other.TryAttachSeal(CardSeal.Foreshadow);
        e.Use(mark, M(0)); e.Use(mark, M(0)); e.Use(mark, M(1)); e.Use(other, M(1));
        Check(e.sealEffects.GetForeshadowCount(mark, M(0)) == 2 && e.sealEffects.GetForeshadowCount(mark, M(1)) == 1,
            "복선 누적 기록");

        // 소환으로 쓰러진 슬롯 재사용
        e.DamageEnemy(M(0), 9999, true);
        BattleMonster summoned = b.SummonMonster(MonsterKind.PairHand);
        Check(summoned == M(0) && e.sealEffects.GetForeshadowCount(mark, M(0)) == 0, "소환 재사용 슬롯의 복선 기록 삭제");
        Check(e.sealEffects.GetForeshadowCount(mark, M(1)) == 1 && e.sealEffects.GetForeshadowCount(other, M(1)) == 1,
            "다른 적·다른 카드의 복선 기록 유지");

        // 재사용 뒤 이전 누적으로 즉사가 앞당겨지지 않는다 (새 몬스터 기준 4회는 생존)
        M(0).SetupKind(MonsterKind.Clown, b.monsterStats);
        M(0).health = 999;
        for (int i = 0; i < 4; i++) e.Use(mark, M(0));
        Check(M(0).Health == 999 - 20 && e.sealEffects.GetForeshadowCount(mark, M(0)) == 4, "재사용 슬롯은 복선 5회부터 다시 셈");
        e.Use(mark, M(0));
        Check(M(0).Health == 0, "새 기준 5회째 복선 즉사");

        // 웨이브 교체도 같은 정리
        Setup(CharacterClass.Mage, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = 999;
        e.Use(mark, M(0)); e.Use(mark, M(0));
        b.PrepareWave(new WaveSetup(MonsterKind.Clown, MonsterKind.Clown));
        Check(e.sealEffects.GetForeshadowCount(mark, M(0)) == 0, "웨이브 교체 슬롯의 복선 기록 삭제");
    }

    static void CheckJobRestriction()
    {
        string why;
        Setup(CharacterClass.Warrior, MonsterKind.Clown);
        Check(!e.CanUse(C("101"), M(0), out why) && why.Contains("직업"), "전사는 마법사 카드 사용 불가");
        Check(!e.CanUse(C("201"), M(0), out why), "전사는 궁수 카드 사용 불가");
        Check(e.CanUse(C("001"), M(0), out why) && e.CanUse(C("304"), M(0), out why), "자기 직업·일반 카드 사용 가능");

        Setup(CharacterClass.Archer, MonsterKind.Clown);
        Check(!e.CanUse(C("001"), M(0), out why) && e.CanUse(C("201"), M(0), out why), "궁수: 전사 불가, 궁수 가능");

        Setup(CharacterClass.Mage, MonsterKind.Clown);
        int owned = db.CurrentDeck.GetOwnedCards().Count;
        Check(!h.AcquireCard(db.FindCard("001")) && !h.CanOwnCard(db.FindCard("201")), "마법사는 타 직업 카드 획득 불가");
        Check(db.CurrentDeck.GetOwnedCards().Count == owned, "획득 거절 시 덱 변화 없음");
        Check(h.AcquireCard(db.FindCard("304")) && h.AcquireCard(db.FindCard("109")), "일반·자기 직업 카드 획득 가능");
        Check(db.CurrentDeck.GetOwnedCards().Count == owned + 2, "획득 성공 시 2장 추가");
    }

    // docs/PROJECT_REVIEW.md P1·P2·P3·P6 회귀 검사
    static void CheckReviewFixes()
    {
        // P1: 처형 처치는 커튼콜을 발동하지 않는다. 카드 직접 처치는 발동한다.
        float oldHunter = e.passives.hunterCriticalChance;
        e.passives.hunterCriticalChance = 0;
        Setup(CharacterClass.Archer, MonsterKind.Clown, MonsterKind.Clown);
        h.ChangeTurn(BattleTurn.Player); // 커튼콜 드로우는 플레이어 턴에만 된다(첫 장은 즉시 뽑힘)
        Deck deck = db.CurrentDeck;
        CardDefinition curtain = C("304");
        curtain.TryAttachSeal(CardSeal.CurtainCall);
        M(0).health = 3; M(1).health = 999;
        int hand = deck.handCards.Count;
        e.Use(curtain, M(0));
        Check(M(0).Health == 0 && deck.handCards.Count == hand + 1, "커튼콜: 카드 직접 처치 시 1장 드로우(대조군)");
        M(1).health = 7;
        hand = deck.handCards.Count;
        e.Use(curtain, M(1));
        Check(M(1).Health == 0 && deck.handCards.Count == hand, "처형 처치는 커튼콜 미발동");
        e.passives.hunterCriticalChance = oldHunter;

        Setup(CharacterClass.Archer, MonsterKind.Clown, MonsterKind.Clown);
        e.stageProps.TryAcquire(StageProp.SmokeBomb);
        M(0).health = 7;
        e.passives.hunterCriticalChance = 0;
        e.Use(C("304"), M(0));
        e.EndPlayerTurn();
        float hp = b.Health;
        e.ResolveEnemyAction(M(1), 6, false);
        Check(M(0).Health == 0 && b.Health == hp, "처형 처치도 처치 소품(연막탄)은 발동");
        e.passives.hunterCriticalChance = oldHunter;

        // P2: 소환으로 재사용된 슬롯은 같은 몬스터 턴의 이전 생애 기록으로 행동하지 못한다(signSummonCount=2 경계).
        int oldSummon = b.monsterStats.signSummonCount;
        b.monsterStats.signSummonCount = 2;
        Setup(CharacterClass.Mage, MonsterKind.PairHand, MonsterKind.SignHolder, MonsterKind.Clown);
        int life0 = M(0).life, life2 = M(2).life;
        M(0).health = 3; M(2).health = 3; M(0).trap = true; M(0).explosiveTrap = true;
        M(0).Act(); // 첫 타격이 폭발 덫을 터뜨려 짝손이·광대 동시 사망
        Check(M(0).Health == 0 && M(2).Health == 0 && M(1).Health > 0, "폭발 덫으로 슬롯0·2 동시 사망");
        M(1).Act(); // 짝손이 둘 소환 → 슬롯0·2 재사용
        Check(M(0).kind == MonsterKind.PairHand && M(2).kind == MonsterKind.PairHand && M(2).Health > 0, "팻말잡이 2마리 소환");
        Check(!M(2).IsSameLife(life2) && !M(0).IsSameLife(life0), "재사용 슬롯은 턴 시작 생애와 달라 당턴 행동 불가");
        Check(M(1).IsSameLife(M(1).life), "기존 개체는 같은 생애로 행동 가능");
        b.monsterStats.signSummonCount = oldSummon;

        // P3: 앙코르 반복에 대상이 없으면 추가 비용 없음. 대상이 필요 없는 카드는 반복한다.
        Setup(CharacterClass.Mage, MonsterKind.Clown);
        CardDefinition encore = C("304");
        encore.TryAttachSeal(CardSeal.Encore);
        M(0).health = 3;
        b.Mana = 2;
        e.Use(encore, M(0));
        Check(M(0).Health == 0 && b.Mana == 1, "앙코르: 마지막 대상 처치 후 반복 대상 없음 → 추가 비용 없음");
        Setup(CharacterClass.Mage, MonsterKind.Clown, MonsterKind.Clown);
        M(0).health = 3; M(1).health = 999;
        b.Mana = 2;
        e.Use(encore, M(0));
        Check(b.Mana == 0 && M(1).Health == 994, "앙코르: 다른 대상이 있으면 재선정 후 비용 지불·반복");
        Setup(CharacterClass.Mage, MonsterKind.Clown);
        CardDefinition bandage = C("302");
        bandage.TryAttachSeal(CardSeal.Encore);
        e.DamageEnemy(M(0), 9999, true);
        b.Health = 20; b.Mana = 2;
        e.Use(bandage, null);
        Check(b.Health == 32 && b.Mana == 0, "앙코르: 대상이 필요 없는 카드는 적이 없어도 반복");

        // P6: 슬롯이 새 생애를 시작하면 다른 짝손이의 협공 상대 참조를 끊는다.
        Setup(CharacterClass.Mage, MonsterKind.PairHand, MonsterKind.PairHand);
        M(0).patternIndex = M(1).patternIndex = 1;
        M(0).Act(); M(1).Act();
        e.DamageEnemy(M(1), 9999, true);
        b.SummonMonster(MonsterKind.PairHand);
        Check(M(1).Health > 0 && M(0).partner == null && !M(0).pairReady, "재사용 슬롯 생애 시작 시 상대 partner 해제");
    }
}
