// Read-only presentation data. Resolving an intent never executes an enemy action.
public enum MonsterIntentKind { Attack, MultiHit, HeavyAttack, Defend, Prepare, CoordinatedAttack, Support, Summon, Unavailable }

public struct MonsterIntent
{
    public MonsterIntentKind kind;
    public MonsterIntentKind? secondary;
    public string value;

    public MonsterIntent(MonsterIntentKind kind, string value = "", MonsterIntentKind? secondary = null)
    {
        this.kind = kind;
        this.value = value;
        this.secondary = secondary;
    }
}
