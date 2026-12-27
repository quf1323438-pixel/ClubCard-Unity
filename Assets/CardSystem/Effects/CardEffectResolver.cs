using System.Collections.Generic;
using UnityEngine;

public class CardEffectResolver : MonoBehaviour
{
    public CardBattleContext context;
    public HandManager hand;
    public CardDatabase database;
    public ArcherCardEffects archerEffects = new ArcherCardEffects();

    public CardSealEffects sealEffects = new CardSealEffects();
    public StagePropEffects stageProps = new StagePropEffects();
    public PlayerPassives passives = new PlayerPassives();
    private CardDefinition activeCard;

    [Header("기획에서 수치가 없는 효과의 테스트값")]
    public float swingDamage = 5;
    public float confusionBreak = 20;
    public float statusDamage = 3;
    public float counterDamage = 4;
    public float criticalMultiplier = 1.5f;
    public float breakPerMana = 20;
    public int statusDuration = 3;

    public int NextChainStep { get { return lastStep > 0 && lastStep < 3 ? lastStep + 1 : 1; } }
    // UI의 현재 큐 표시용. 연계 판정/상태 변경은 기존 Use 경로만 수행한다.
    public int CurrentChainStep { get { return lastStep; } }

    public int momentum;
    public int nextSpellDiscount;
    public bool retreatPending;
    public bool guaranteedCounter;
    public float counterChance;
    public CardTarget prey;
    public bool StageEnded { get; private set; }
    // 연출용 읽기 전용 카운터: 실제 처리된 적 타격 시도 수(덫·반사로 막힌 타격 포함). 규칙 판정에 쓰지 않는다.
    public int EnemyHitCalls { get; private set; }

    private int lastStep;
    private float pendingHeal;
    private int pendingDraw;
    private float endBlock;
    private bool focus;
    private bool poisonNext;
    private bool blockSpell;
    private bool pendingReflect;
    private bool reflect;
    private bool critical;
    private float criticalBaseChance;
    private bool dealtDamage;
    private bool enemyWeaponBroken; // 현재 적 행동 1회 동안 무기 파괴 적용 여부
    private List<CardTarget> hitTargets = new List<CardTarget>();
    private bool replaying;
    private bool burningHand;
    private bool endTurnRequested;
    private List<CardDefinition> history = new List<CardDefinition>();
    private List<CardDefinition> returnNextTurn = new List<CardDefinition>();

    public void ResetStage()
    {
        momentum = lastStep = nextSpellDiscount = 0;
        archerEffects.ResetStage();
        passives.ResetStage();
        sealEffects.ResetStage();
        stageProps.ResetStage();
        activeCard = null;
        pendingHeal = endBlock = 0;
        pendingDraw = 0;
        counterChance = 0;
        retreatPending = guaranteedCounter = focus = poisonNext = false;
        blockSpell = pendingReflect = reflect = false;
        replaying = burningHand = false;
        endTurnRequested = false;
        prey = null;
        StageEnded = false;
        history.Clear();
        returnNextTurn.Clear();
        for (int i = 0; i < context.Targets.Count; i++) context.Targets[i].ClearCardState();
    }

    public void BeginPlayerTurn()
    {
        history.Clear();
        lastStep = nextSpellDiscount = 0; //연계 & 카드할인비용
        focus = retreatPending = false;
        reflect = false;
        pendingDraw += stageProps.BeginPlayerTurn(context);
        for (int i = 0; i < context.Targets.Count; i++)
            if (context.Targets[i].outsideTurns > 0) context.Targets[i].outsideTurns--;
        context.Block = 0;
        context.Health = Mathf.Min(context.MaxHealth, context.Health + pendingHeal);
        pendingHeal = 0;
        for (int i = 0; i < returnNextTurn.Count; i++)
        {
            CardDefinition card = returnNextTurn[i];
            Deck deck = database.CurrentDeck;
            if (deck.discardPile.Remove(card) || deck.drawPile.Remove(card)) hand.ReturnCard(card);
        }
        returnNextTurn.Clear();
        passives.BeginPlayerTurn(this, Job);
    }

    public CharacterClass Job { get { return hand != null ? hand.SelectedJob : CharacterClass.None; } }

    // 마법사 직업 카드는 CardDatabase 로딩 때 "Spell"로 통일된다. 직접 만든 카드도 같은 판정을 받게 직업도 확인한다.
    public static bool IsSpell(CardDefinition card)
    {
        return card.cardCategory == "Spell" || card.characterClass == CharacterClass.Mage;
    }

    // 궁수 사냥꾼의 눈/사냥감: 카드 직접 피해(Hit)가 아닌 플레이어 피해(사냥개·지속 피해·폭발 덫·반사·반격)의 치명타.
    // Hit과 확산은 Hit 안에서 이미 판정하므로 여기서 다시 굴리지 않는다(이중 치명타 방지).
    public float PlayerDamageCritical(CardTarget target, float damage)
    {
        if (Job != CharacterClass.Archer || damage <= 0) return damage;
        float chance = CombatRules.CriticalChance(0, true, passives.hunterCriticalChance,
            target == prey, passives.preyCriticalChance);
        if (Random.value < chance / 100f) damage *= criticalMultiplier;
        return damage;
    }

    // 적 슬롯을 새 몬스터로 다시 쓸 때 이전 몬스터를 가리키던 기록을 지운다.
    public void ForgetEnemy(CardTarget enemy)
    {
        if (prey == enemy) prey = null;
        passives.ForgetEnemy(enemy);
        sealEffects.ForgetEnemy(enemy);
    }

    public int ConsumeExtraDraw()
    {
        int count = pendingDraw;
        pendingDraw = 0;
        return count;
    }

    public void EndPlayerTurn()
    {
        stageProps.EndPlayerTurn();
        context.Block += endBlock;
        endBlock = 0;
        reflect = pendingReflect;
        pendingReflect = false;
        passives.EndPlayerTurn(this, Job);
    }

    public int GetCost(CardDefinition card)
    {
        if (card.freeUntilPlayed) return 0;
        int cost = card.cost - card.costReduction;
        if (focus && card.chainStep > 0) cost--;
        if (IsSpell(card)) cost -= nextSpellDiscount;
        return Mathf.Max(0, cost);
    }

    public bool CanUse(CardDefinition card, CardTarget target, out string reason)
    {
        reason = "";
        if (target == null) target = context.SelectedTarget;
        bool linked = lastStep > 0 && sealEffects.GetChainStep(card, lastStep) == lastStep + 1;
        if (StageEnded) reason = "스테이지가 끝났습니다.";
        else if (!CanJobUse(card, Job)) reason = "다른 직업의 카드는 사용할 수 없습니다.";
        else if ((card.cardId == "209" || card.cardId == "212") && archerEffects.companionCount >= ArcherCardEffects.HoundLimit) reason = "사냥개는 최대 1마리만 소환할 수 있습니다.";
        else if (context.Health <= 0) reason = "플레이어가 쓰러졌습니다.";
        else if (context.Mana < GetCost(card) && !passives.CanBloodCast(Job, card, GetCost(card), context.Mana, context.Health))
            reason = "마나가 부족합니다.";
        else if (NeedsTarget(card, linked) && (target == null || !target.IsAvailable())) reason = "사용 가능한 대상을 선택해주세요.";
        else if (card.cardId == "309" && hand.AvailableCardCount() - 1 < 4) reason = "태울 카드 4장이 필요합니다.";
        return reason.Length == 0;
    }

    // [확정] 직업 카드는 그 직업만, 일반 카드는 모두 사용 가능.
    public static bool CanJobUse(CardDefinition card, CharacterClass job)
    {
        return card != null && (card.characterClass == CharacterClass.Common || card.characterClass == job);
    }

    // 지금 사용하면 연계가 성립하는지까지 반영한 대상 필요 여부(연출 예약 판단용, 읽기 전용).
    // 예: 105는 연계 시 HitAll이라 대상 불필요 → 단일 대상 타격 연출 대상이 아니다.
    public bool NeedsTargetNow(CardDefinition card)
    {
        bool linked = lastStep > 0 && sealEffects.GetChainStep(card, lastStep) == lastStep + 1;
        return NeedsTarget(card, linked);
    }

    public bool NeedsTarget(CardDefinition card, bool linked)
    {
        switch (card.cardId)
        {
            case "001": case "002": case "003": case "004": case "005":
            case "101": case "102": case "106": case "109": case "110":
            case "201": case "203": case "204": case "205": case "206":
            case "207": case "208": case "211": case "303": case "304":
            case "306": case "311": case "314": return true;
            case "105": return !linked;
        }
        return false;
    }

    public void Use(CardDefinition card, CardTarget target)
    {
        endTurnRequested = false;
        if (target == null) target = context.SelectedTarget;
        int cost = GetCost(card);
        if (context.Mana < cost)
        {
            // 피로 맺힌 주문: 부족한 마나만큼 체력으로 낸다. CanUse에서 가능 여부를 이미 확인했다.
            context.Health -= CombatRules.BloodCost(cost, context.Mana, passives.bloodHealthPerMana);
            context.Mana = 0;
            passives.bloodCastsThisTurn++;
        }
        else context.Mana -= cost;
        card.freeUntilPlayed = false;
        if (IsSpell(card)) nextSpellDiscount = 0;
        bool endAfterThis = retreatPending;
        retreatPending = false;
        int step = sealEffects.GetChainStep(card, lastStep);
        bool linked = lastStep > 0 && step == lastStep + 1;
        Apply(card, target, linked, cost);
        stageProps.CardPlayed(context, step, linked);
        passives.CardUsed(this, Job, card, target, NeedsTarget(card, linked), step, linked);
        if (card.cardId != "111") history.Add(card);
        lastStep = step;
        if (endAfterThis) RequestEndTurn();
        // 자동 시전 묶음까지 끝내고 방어·반사 예약을 적용한 뒤 턴을 넘긴다.
        // HandManager가 사용한 카드를 버린 뒤 종료 요청을 가져간다.
    }

    // 효과만 재실행한다. 사용 횟수·이력·연계 진행은 Use에서 한 번만 처리한다.
    private void Apply(CardDefinition card, CardTarget target, bool linked, int repeatCost = -1)
    {
        if (StageEnded || (NeedsTarget(card, linked) && (target == null || !target.IsAvailable()))) return;
        if (repeatCost < 0) repeatCost = GetCost(card);
        card.freeUntilPlayed = false;
        ApplyOnce(card, target, linked);
        // 앵콜 자체를 다시 호출하지 않는다. 추가 비용이 부족하면 첫 효과만 실행한다.
        // [임시] 대상이 필요한 카드인데 남은 대상이 없으면 반복하지 않고 추가 비용도 내지 않는다.
        if (card.Seal == CardSeal.Encore && !StageEnded && context.Mana >= repeatCost)
        {
            if (target == null || !target.IsAvailable()) target = RandomTarget();
            if (!NeedsTarget(card, linked) || target != null)
            {
                context.Mana -= repeatCost;
                ApplyOnce(card, target, linked);
            }
        }
    }

    private void ApplyOnce(CardDefinition card, CardTarget target, bool linked)
    {
        // 데우스 등의 중첩 효과가 끝나면 바깥 카드의 상태로 돌아간다.
        CardDefinition previousCard = activeCard;
        bool previousCritical = critical;
        float previousChance = criticalBaseChance;
        bool previousDamage = dealtDamage;
        List<CardTarget> previousHits = hitTargets;
        activeCard = card;
        critical = dealtDamage = false;
        hitTargets = new List<CardTarget>();
        sealEffects.BeforeEffect(this, card, target, NeedsTarget(card, linked));
        float chance = card.criticalChanceBonus;
        if (linked && (card.cardId == "203" || (card.cardId == "205" && target == prey))) chance += 15;
        criticalBaseChance = chance;
        if (chance > 0) critical = Random.value < Mathf.Clamp(chance, 0, 100) / 100f;

        if (card.characterClass == CharacterClass.Warrior) WarriorCardEffects.Apply(this, card, target, linked);
        else if (card.characterClass == CharacterClass.Mage) MageCardEffects.Apply(this, card, target, linked);
        else if (card.characterClass == CharacterClass.Archer) archerEffects.Apply(this, card, target, linked);
        else ApplyCommon(card, target);

        // 궁수의 일반 공격 카드도 추가 공격 대상이다. 카드 직업 대신 선택 직업으로 확인한다.
        if (hand.SelectedJob == CharacterClass.Archer)
            archerEffects.AfterCardPlayed(this, card, target, dealtDamage);
        if (Job == CharacterClass.Archer) ExecuteHitTargets(card);
        activeCard = previousCard;
        critical = previousCritical;
        criticalBaseChance = previousChance;
        dealtDamage = previousDamage;
        hitTargets = previousHits;
    }

    // 궁수 처형: 이번 카드 효과로 직접 맞은 일반 적 중 체력이 기준 이하인 적을 처치한다.
    private void ExecuteHitTargets(CardDefinition card)
    {
        for (int i = 0; i < hitTargets.Count; i++)
        {
            CardTarget t = hitTargets[i];
            // 처형은 직업 패시브 처치다. 카드 피해가 아니므로 출처 카드를 넘기지 않는다(커튼콜 제외).
            // 처치 소품(연막탄 등)은 모든 처치를 인정하므로 DamageEnemy 안에서 그대로 발동한다.
            if (CombatRules.CanExecute(t.Health, passives.executeHealth, t.IsBoss))
                DamageEnemy(t, t.Health, true, null, true);
        }
    }

    public bool WasDirectHit(CardTarget target) { return hitTargets.Contains(target); }

    // 카드의 직접 피해만 강화/관통/확산을 적용한다. 사냥개 등은 DamageEnemy를 사용한다.
    public bool Hit(CardTarget target, float damage)
    {
        if (target == null || !target.IsAvailable()) return false;
        dealtDamage = true;
        CardDefinition card = activeCard;
        if (!hitTargets.Contains(target)) hitTargets.Add(target);
        if (card != null) damage += card.damageBonus;
        // 전사 기세 몰아치기: 기세1당 전사 카드 직접 피해 증가 (다단 공격은 타격마다 [임시])
        if (card != null && Job == CharacterClass.Warrior && card.characterClass == CharacterClass.Warrior)
            damage += momentum * passives.momentumDamagePerStack;
        bool isCritical = critical;
        // 궁수 사냥꾼의 눈/사냥감: 대상마다 확률이 달라 타격마다 판정한다.
        if (card != null && Job == CharacterClass.Archer)
        {
            float chance = CombatRules.CriticalChance(criticalBaseChance, true, passives.hunterCriticalChance,
                target == prey, passives.preyCriticalChance);
            isCritical = Random.value < chance / 100f;
        }
        if (isCritical) damage *= criticalMultiplier;
        if (card != null && card.Seal == CardSeal.Collapse) AddBreak(target, sealEffects.collapseBreak);
        bool pierce = card != null && card.Seal == CardSeal.Pierce;
        float healthBefore = target.Health;
        float blockBefore = target.Block;
        bool killed = DamageEnemy(target, damage, pierce, card);
        if (!pierce && damage > 0 && blockBefore >= damage && target.Health == healthBefore)
            stageProps.AttackBlocked(this, card, target);
        if (poisonNext && damage > 0)
        {
            if (!killed) target.poisonTurns = statusDuration;
            poisonNext = false;
        }
        if (card != null && card.Seal == CardSeal.Spread)
            for (int i = 0; i < context.Targets.Count; i++) DamageEnemy(context.Targets[i], damage * 0.5f, false, card);
        return killed;
    }

    // 모든 적 피해의 공통 입구. 살아 있던 적이 죽는 순간에만 처치를 알린다.
    public bool DamageEnemy(CardTarget target, float damage, bool ignoreBlock = false, CardDefinition sourceCard = null, bool allowOutside = false)
    {
        if (target == null || target.Health <= 0) return false;
        if (!allowOutside && !target.IsAvailable()) return false;
        bool killed = target.TakeDamage(damage, ignoreBlock);
        if (killed)
        {
            stageProps.EnemyKilled();
            sealEffects.AfterKill(this, sourceCard);
        }
        return killed;
    }

    public void AddBreak(CardTarget target, float amount)
    {
        if (target == null || !target.IsAvailable()) return;
        float previous = target.breakGauge;
        target.AddBreak(amount);
        if (previous < 100 && target.breakGauge >= 100) stageProps.EnemyBroken(this, target);
    }

    public void GainBlock(float amount)
    {
        if (activeCard != null) amount += activeCard.blockBonus;
        context.Block += amount;
    }

    public void HitAll(float damage)
    {
        for (int i = 0; i < context.Targets.Count; i++) Hit(context.Targets[i], damage);
    }

    public CardTarget RandomTarget()
    {
        List<CardTarget> available = new List<CardTarget>();
        for (int i = 0; i < context.Targets.Count; i++)
            if (context.Targets[i].IsAvailable()) available.Add(context.Targets[i]);
        if (available.Count == 0) return null;
        return available[Random.Range(0, available.Count)];
    }

    public void Draw(int count)
    {
        if (activeCard != null) count += activeCard.drawBonus;
        for (int i = 0; i < count; i++) hand.DrawEffectCard();
    }

    // exhaustOnPlay: 뽑을 더미에 넣는 복사본을 '사용 시 소멸'로 만든다(자기 복제 카드가 덱을 무한히 불리지 않게).
    public void AddCard(string id, bool toDrawPile, bool exhaustOnPlay = false)
    {
        CardDefinition card = database.FindCard(id);
        if (card == null) return;
        if (toDrawPile)
        {
            CardDefinition copy = card.CreateCopy();
            copy.temporary = true;
            if (exhaustOnPlay)
            {
                copy.exhaustOnPlay = true;
                copy.description += "\n<size=80%>(복사본: 사용 시 소멸)</size>";
            }
            database.CurrentDeck.drawPile.Add(copy);
        }
        else hand.GiveCard(card);
    }

    public void QueueReturn(CardDefinition card) { returnNextTurn.Add(card); }
    public int ExhaustHand(string id) { return hand.ExhaustHand(id); }

    public void ReplayLastSpells(int count)
    {
        for (int i = history.Count - 1; i >= 0 && count > 0; i--)
        {
            if (!IsSpell(history[i])) continue;
            hand.GiveCard(history[i]);
            count--;
        }
    }

    public void ReplayTurn()
    {
        // 자동 시전된 데우스가 다시 전체 재시전을 시작하지 않게 한다.
        if (replaying) return;
        replaying = true;
        CardDefinition[] previous = history.ToArray();
        for (int i = 0; i < previous.Length && !StageEnded; i++)
            Apply(previous[i], RandomTarget(), false);
        replaying = false;
    }

    public void RequestEndTurn() { endTurnRequested = true; }

    public bool ConsumeEndTurnRequest()
    {
        bool requested = endTurnRequested;
        endTurnRequested = false;
        return requested;
    }

    private void ApplyCommon(CardDefinition card, CardTarget target)
    {
        switch (card.cardId)
        {
            case "301": pendingHeal += 12 + card.healBonus; break;
            case "302": context.Health = Mathf.Min(context.MaxHealth, context.Health + 6 + card.healBonus); break;
            case "303": target.weaponBrokenTurns = 2; break;
            case "304": Hit(target, swingDamage); break;
            case "305": blockSpell = true; break;
            case "306": target.silenceTurns = 1; break;
            case "307": poisonNext = true; break;
            case "308": pendingReflect = true; break;
            case "309":
                if (hand.AvailableCardCount() < 4) break;
                hand.ExhaustDeckCards(4);
                HitAll(8);
                break;
            case "310": focus = true; break;
            case "311": target.outsideTurns = 1; break;
            case "312": pendingDraw += 3 + card.drawBonus; RequestEndTurn(); break;
            case "313": endBlock += 4 + card.blockBonus; break;
            case "314": AddBreak(target, confusionBreak + card.breakBonus); break;
            case "315":
                // 재연이 손에 복사한 불타는 손까지 중첩해 태우지 않는다.
                if (burningHand) break;
                burningHand = true;
                CardDefinition[] burned = hand.ExhaustAllHand();
                for (int i = 0; i < burned.Length && !StageEnded; i++) Apply(burned[i], RandomTarget(), false);
                burningHand = false;
                break;
            case "316":
                context.Health *= 0.5f;
                StageEnded = true;
                RequestEndTurn();
                context.EndStage(false);
                break;
        }
    }

    // 예전 단일 피해 몬스터와 테스트용 더미가 쓰는 입구: 행동 시작 1회 + 타격 1회.
    public void ResolveEnemyAction(CardTarget enemy, float damage, bool isSpell, bool isCritical = false)
    {
        if (BeginEnemyAction(enemy, isSpell)) EnemyHit(enemy, damage, isSpell, isCritical);
    }

    // 적 행동 1회의 시작. 지속 피해·기절·브레이크·침묵·무기 파괴 횟수는 여기서만 줄어든다.
    // 다단 공격이라도 행동당 한 번만 호출한다. 행동할 수 있으면 true.
    public bool BeginEnemyAction(CardTarget enemy, bool isSpell)
    {
        enemyWeaponBroken = false;
        if (enemy.Health <= 0) return false;
        // 이미 걸린 지속 피해는 퇴출 상태에서도 남은 횟수에 맞춰 적용한다.
        if (enemy.burnTurns > 0) { DamageEnemy(enemy, PlayerDamageCritical(enemy, statusDamage), true, null, true); enemy.burnTurns--; }
        if (enemy.poisonTurns > 0) { DamageEnemy(enemy, PlayerDamageCritical(enemy, statusDamage), true, null, true); enemy.poisonTurns--; }
        bool skip = enemy.Health <= 0;
        if (enemy.outsideTurns > 0) skip = true;
        if (enemy.stunTurns > 0) { enemy.stunTurns--; skip = true; }
        if (enemy.breakGauge >= 100) { enemy.breakGauge = 0; skip = true; }
        if (isSpell && enemy.silenceTurns > 0) skip = true;
        if (enemy.silenceTurns > 0) enemy.silenceTurns--;
        if (enemy.weaponBrokenTurns > 0) { enemyWeaponBroken = true; enemy.weaponBrokenTurns--; }
        return !skip;
    }

    // 적 공격 타격 1회. 다단 공격은 타격 수만큼 호출한다. 방어·지원 행동은 호출하지 않는다.
    public void EnemyHit(CardTarget enemy, float damage, bool isSpell, bool isCritical = false)
    {
        if (enemy.Health <= 0 || context.Health <= 0) return;
        EnemyHitCalls++;
        if (enemyWeaponBroken) damage = Mathf.Max(0, damage - 3);
        else if (isCritical) damage *= criticalMultiplier;
        // 주문 차단·덫·반사는 타격 1회를 막는다 [임시].
        if (isSpell && blockSpell) { blockSpell = false; return; }
        if (!isSpell && enemy.trap)
        {
            enemy.trap = false;
            if (enemy.explosiveTrap)
            {
                enemy.explosiveTrap = false;
                for (int i = 0; i < context.Targets.Count; i++)
                    DamageEnemy(context.Targets[i], PlayerDamageCritical(context.Targets[i], 3));
            }
            return;
        }
        if (!isSpell && reflect) { reflect = false; DamageEnemy(enemy, PlayerDamageCritical(enemy, damage)); return; }
        if (stageProps.IsStealthed) return;
        // 전사 기세: 피해를 받을 때 기세1을 소비해 피해 감소(최소1).
        float guarded;
        if (Job == CharacterClass.Warrior && momentum > 0 && CombatRules.TryMomentumGuard(damage, passives.momentumGuard, out guarded))
        {
            damage = guarded;
            momentum--;
        }
        float blocked = Mathf.Min(context.Block, damage);
        context.Block -= blocked;
        float lostHealth = damage - blocked;
        context.Health = Mathf.Max(0, context.Health - lostHealth);
        if (lostHealth > 0 && context.Health > 0)
        {
            bool counter = guaranteedCounter || Random.value < counterChance / 100f;
            guaranteedCounter = false;
            if (counter) DamageEnemy(enemy, PlayerDamageCritical(enemy, counterDamage));
            // 전투의 함성 반격은 카드 반격이 나가지 않은 타격에만 굴린다(한 타격에 반격 1회).
            else if (passives.battleCryReady && Random.value < passives.battleCryCounterChance / 100f)
                DamageEnemy(enemy, passives.battleCryCounterDamage);
        }
    }
}
