using UnityEngine;

[System.Serializable]
public class ArcherCardEffects
{
    [Header("사냥개 테스트 수치")]
    public float houndDamage = 2;
    public const int HoundLimit = 1;
    public int maxHounds = HoundLimit;
    [System.NonSerialized] public int attackSerial;
    public int companionCount;
    [System.NonSerialized] public bool deferStrikes;
    public sealed class Strike { public CardTarget target; public float damage; public int life; public bool executeEligible; }
    [System.NonSerialized] public System.Collections.Generic.Queue<Strike> pendingStrikes = new System.Collections.Generic.Queue<Strike>();
    public float ResolveStrike(CardEffectResolver e, Strike strike)
    {
        CardTarget target = strike.target;
        if (target == null || !target.IsAvailable() || (target is BattleMonster monster && monster.life != strike.life)) target = e.RandomTarget();
        if (target != strike.target) strike.executeEligible = false;
        strike.target = target;
        if (target == null || !target.IsAvailable() || companionCount <= 0 || e.StageEnded) return 0;
        float before = target.Health;
        attackSerial++;
        GameAudio.HoundAttack();
        e.DamageEnemy(target, e.PlayerDamageCritical(target, strike.damage));
        if (strike.executeEligible && e.Job == CharacterClass.Archer && CombatRules.CanExecute(target.Health,e.passives.executeHealth,target.IsBoss)) e.DamageEnemy(target,target.Health,true,null,true);
        return Mathf.Max(0, before - target.Health);
    }
    public float nextHoundBonus;

    public void ResetStage()
    {
        pendingStrikes.Clear(); deferStrikes = false;
        companionCount = 0;
        nextHoundBonus = 0;
    }

    // 궁수 직업 카드뿐 아니라 일반 공격 카드 사용 후에도 호출한다.
    public void AfterCardPlayed(CardEffectResolver e, CardDefinition card, CardTarget target, bool dealtDamage)
    {
        if (!dealtDamage || card.cardCategory != "Attack") return;
        if (target == null || !target.IsAvailable()) target = e.RandomTarget();
        HoundAttack(e, target);
    }

    private void HoundAttack(CardEffectResolver e, CardTarget target)
    {
        if (target == null || !target.IsAvailable()) return;
        if (companionCount <= 0) return;
        var strike = new Strike { target = target, damage = houndDamage + nextHoundBonus, executeEligible = e.WasDirectHit(target), life = target is BattleMonster monster ? monster.life : 0 };
        nextHoundBonus = 0;
        if (deferStrikes) pendingStrikes.Enqueue(strike);
        else ResolveStrike(e, strike);
    }

    public void Apply(CardEffectResolver e, CardDefinition card, CardTarget target, bool linked)
    {
        switch (card.cardId)
        {
            case "201":
                bool isPrey = target != null && target == e.prey;
                e.Hit(target, 4);
                if (isPrey)
                    e.Draw(1);
                break;
            case "202":
                e.HitAll(2);
                break;
            case "203":
                e.Hit(target, linked ? 5 : 4);
                break;
            case "204":
                e.Hit(target, linked ? 6 : 5);
                e.retreatPending = true;
                break;
            case "205":
                e.Hit(target, linked ? 9 : 6);
                break;
            case "206":
                e.prey = target;
                break;
            case "207":
                if (target != null)
                    target.trap = true;
                break;
            case "208":
                if (target != null)
                {
                    target.trap = true;
                    target.explosiveTrap = true;
                }
                break;
            case "209":
            case "212":
                maxHounds = HoundLimit;
                companionCount = HoundLimit;
                GameAudio.HoundSummon();
                break;
            case "210":
                nextHoundBonus += 4;
                break;
            case "211":
                if (companionCount > 0)
                {
                    e.Hit(target, 5);
                    HoundAttack(e, target);
                }
                else
                    e.Hit(target, 3);
                break;
        }
    }
}
