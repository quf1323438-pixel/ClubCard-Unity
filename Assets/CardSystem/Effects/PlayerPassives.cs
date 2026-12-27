using System.Collections.Generic;
using UnityEngine;

// 직업 자동 패시브. 카드 자체 효과(기세 카드, 사냥개 등)와는 별개다.
// 선택 직업(HandManager.SelectedJob)이 맞을 때만 발동한다.
// [확정]/[임시] 구분과 이유: docs/COMBAT_TEST_SETTINGS.md
[System.Serializable]
public class PlayerPassives
{
    [Header("전사: 기세 몰아치기 / 전투의 함성 / 압박")]
    public float momentumDamagePerStack = 2;   // [확정] 기세1당 전사 카드 피해+2
    public float momentumGuard = 3;            // [확정] 피해 받을 때 기세1 소비, 피해-3(최소1)
    public float battleCryCounterChance = 50;  // [확정] 반격 확률(%)
    public float battleCryCounterDamage = 4;   // [임시] 반격 피해
    public float battleCryBlock = 4;           // [확정] 마지막 카드가 일반 카드일 때 방어도
    public float pressureBreak = 30;           // [임시] 같은 대상 1→2→3 완성 추가 브레이크

    [Header("마법사: 주문 폭풍 / 마법 준비 / 피로 맺힌 주문")]
    public float spellStormDamage = 3;         // [임시] 3·6·9번째 주문 때 모든 적 피해
    public int preparedSpellCount = 1;         // [임시] 턴 종료 때 자동으로 준비하는 주문 수
    public float bloodHealthPerMana = 2;       // [임시] 부족한 마나1당 체력
    public int bloodCastPerTurn = 2;           // [확정] 턴당 최대 횟수

    [Header("궁수: 처형 / 사냥감 조준 / 사냥꾼의 눈")]
    public float executeHealth = 5;            // [확정] 보스 제외, 체력 5 이하 처형
    public float hunterCriticalChance = 8;     // [확정] 모든 카드 피해 치명타 +8%
    public float preyCriticalChance = 20;      // [확정] 사냥감 대상 치명타 +20% (합산 방식은 임시)
    public string aimCardId = "206";           // 매 턴 0코스트로 받는 조준 카드

    // ---- 전투 중 상태 (Inspector 표시 안 함) ----
    [System.NonSerialized] public bool battleCryReady;     // 이번 몬스터 턴 반격 준비
    [System.NonSerialized] public int spellsThisTurn;
    [System.NonSerialized] public int bloodCastsThisTurn;
    [System.NonSerialized] public CardDefinition lastPlayedCard;
    private CardTarget pressureTarget;
    private int pressureStep;
    private List<CardDefinition> preparedSpells = new List<CardDefinition>();

    public void ResetStage()
    {
        battleCryReady = false;
        spellsThisTurn = bloodCastsThisTurn = 0;
        lastPlayedCard = null;
        pressureTarget = null;
        pressureStep = 0;
        preparedSpells.Clear();
    }

    // 적 슬롯을 다른 몬스터로 다시 쓸 때 예전 기록을 지운다.
    public void ForgetEnemy(CardTarget enemy)
    {
        if (pressureTarget == enemy) { pressureTarget = null; pressureStep = 0; }
    }

    // CardEffectResolver.BeginPlayerTurn에서 1회 호출. 방어도 초기화 이후다.
    public void BeginPlayerTurn(CardEffectResolver e, CharacterClass job)
    {
        battleCryReady = false;
        spellsThisTurn = bloodCastsThisTurn = 0;
        lastPlayedCard = null;
        pressureTarget = null;
        pressureStep = 0;

        // 마법 준비: 지난 턴에 준비한 주문을 0코스트로 돌려받는다. 복사하지 않고 그 카드 그대로.
        Deck deck = e.database.CurrentDeck;
        for (int i = 0; i < preparedSpells.Count; i++)
        {
            CardDefinition card = preparedSpells[i];
            if (deck.discardPile.Remove(card) || deck.drawPile.Remove(card))
            {
                card.freeUntilPlayed = true;
                e.hand.ReturnCard(card);
            }
        }
        preparedSpells.Clear();

        // 사냥감 조준: 매 턴 0코스트 조준 카드 지급. 사용하거나 턴이 끝나면 소멸한다(누적 방지).
        if (job == CharacterClass.Archer)
        {
            CardDefinition original = e.database.FindCard(aimCardId);
            if (original != null)
            {
                CardDefinition aim = original.CreateCopy();
                aim.temporary = true;
                aim.passiveGranted = true;
                aim.freeUntilPlayed = true;
                e.hand.ReturnCard(aim);
            }
        }
    }

    // CardEffectResolver.EndPlayerTurn에서 1회 호출. 손패를 버리기 전이다.
    public void EndPlayerTurn(CardEffectResolver e, CharacterClass job)
    {
        if (job == CharacterClass.Warrior && lastPlayedCard != null)
        {
            // 전투의 함성: 마지막 카드가 직업 카드면 반격 준비, 일반 카드면 방어도.
            if (lastPlayedCard.characterClass == CharacterClass.Warrior) battleCryReady = true;
            else if (lastPlayedCard.characterClass == CharacterClass.Common) e.context.Block += battleCryBlock;
        }

        if (job == CharacterClass.Mage)
        {
            // [임시] 고르는 화면이 없으므로 손패 앞쪽 주문부터 자동으로 준비한다. 111은 원래 손에 남으므로 제외.
            preparedSpells.Clear();
            List<CardDefinition> hand = e.database.CurrentDeck.handCards;
            for (int i = 0; i < hand.Count && preparedSpells.Count < preparedSpellCount; i++)
                if (hand[i].cardId != "111" && CardEffectResolver.IsSpell(hand[i])) preparedSpells.Add(hand[i]);
        }

        // 사냥감 표식은 현재 플레이어 턴 종료까지.
        if (job == CharacterClass.Archer) e.prey = null;
    }

    // 직접 사용한 카드 1장마다 1회. 앙코르·자동 재시전은 세지 않는다.
    public void CardUsed(CardEffectResolver e, CharacterClass job, CardDefinition card, CardTarget target, bool singleTarget, int step, bool linked)
    {
        lastPlayedCard = card;

        if (job == CharacterClass.Warrior)
        {
            // 기세 몰아치기: 연계3을 제외한 전사 카드 +1, 연계3은 카드 효과 뒤 전부 소비.
            if (card.characterClass == CharacterClass.Warrior)
            {
                if (step == 3) e.momentum = 0;
                else e.momentum++;
            }
            UpdatePressure(e, target, singleTarget, step, linked);
        }

        if (job == CharacterClass.Mage && CardEffectResolver.IsSpell(card))
        {
            spellsThisTurn++;
            if (CombatRules.IsSpellStormCount(spellsThisTurn))
            {
                // 주문 폭풍: 모든 적에게 1회. 카드 강화·치명타와 무관한 공용 피해 통로를 쓴다.
                for (int i = 0; i < e.context.Targets.Count; i++)
                    e.DamageEnemy(e.context.Targets[i], spellStormDamage);
            }
        }
    }

    // 압박: 같은 단일 대상에게 직접 사용한 연계 1→2→3이 이어지면 추가 브레이크.
    private void UpdatePressure(CardEffectResolver e, CardTarget target, bool singleTarget, int step, bool linked)
    {
        if (!singleTarget || target == null) { pressureStep = 0; pressureTarget = null; return; }
        if (step == 1)
        {
            pressureStep = 1;
            pressureTarget = target;
        }
        else if (linked && step == pressureStep + 1 && target == pressureTarget)
        {
            pressureStep = step;
            if (step == 3)
            {
                e.AddBreak(target, pressureBreak);
                pressureStep = 0;
                pressureTarget = null;
            }
        }
        else
        {
            pressureStep = 0;
            pressureTarget = null;
        }
    }

    // 피로 맺힌 주문을 쓸 수 있는지. 자해로 쓰러질 수 있으면 허용하지 않는다[임시].
    public bool CanBloodCast(CharacterClass job, CardDefinition card, int cost, int mana, float health)
    {
        if (job != CharacterClass.Mage || !CardEffectResolver.IsSpell(card)) return false;
        if (bloodCastsThisTurn >= bloodCastPerTurn) return false;
        return health - CombatRules.BloodCost(cost, mana, bloodHealthPerMana) > 0;
    }
}
