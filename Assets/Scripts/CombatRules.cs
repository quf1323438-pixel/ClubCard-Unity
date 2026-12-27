using System;

// Unity 없이도 검사할 수 있는 작은 계산만 모아 둔다. (UnityEngine을 쓰지 않는다)
public static class CombatRules
{
    // 전투 스테이지 첫 턴은 시작 마나, 이후 턴(다음 웨이브 포함)은 +growth, 상한 cap.
    public static int NextMaxMana(bool firstTurnOfStage, int currentMax, int startMana, int growth, int cap)
    {
        if (firstTurnOfStage) return startMana;
        return Math.Min(cap, currentMax + growth);
    }

    // 전투 스테이지 첫 턴은 첫 턴 드로우, 이후는 일반 드로우.
    public static int DrawCount(bool firstTurnOfStage, int firstTurnDraw, int laterTurnDraw)
    {
        return firstTurnOfStage ? firstTurnDraw : laterTurnDraw;
    }

    // 손패가 이미 가득 찼으면 새 카드는 소멸한다.
    public static bool HandIsFull(int handCount, int handLimit)
    {
        return handCount >= handLimit;
    }

    // 전사 기세: 받는 피해를 reduction만큼 줄이되 최소 1은 받는다.
    // 피해가 1 이하이면 줄일 것이 없으므로 기세를 쓰지 않는다(false).
    public static bool TryMomentumGuard(float damage, float reduction, out float reduced)
    {
        reduced = damage;
        if (damage <= 1) return false;
        reduced = Math.Max(1f, damage - reduction);
        return true;
    }

    // 마법사 피로 맺힌 주문: 부족한 마나만큼만 체력으로 낸다.
    public static float BloodCost(int cost, int mana, float healthPerMana)
    {
        if (mana >= cost) return 0;
        return (cost - mana) * healthPerMana;
    }

    // 마법사 주문 폭풍: 한 턴의 3·6·9번째 주문.
    public static bool IsSpellStormCount(int spellCount)
    {
        return spellCount == 3 || spellCount == 6 || spellCount == 9;
    }

    // 궁수 처형: 보스가 아니고 살아 있으며 체력이 기준 이하.
    public static bool CanExecute(float health, float executeHealth, bool isBoss)
    {
        return !isBoss && health > 0 && health <= executeHealth;
    }

    // 치명타 확률 합산 [임시: 단순 합산, 최대 100%].
    public static float CriticalChance(float baseChance, bool archer, float hunterBonus, bool isPrey, float preyBonus)
    {
        float chance = baseChance;
        if (archer) chance += hunterBonus;
        if (archer && isPrey) chance += preyBonus;
        return Math.Max(0f, Math.Min(100f, chance));
    }
}
