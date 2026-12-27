using UnityEngine;
using UnityEngine.EventSystems;

// 전투 몬스터 한 마리(적 슬롯 하나). 죽어도 자동 부활하지 않는다.
// kind에 따라 고정 패턴으로 행동한다. Practice는 기존 단일 공격 연습 몬스터다.
// 수치는 BattleContext.monsterStats(Inspector)에서 복사해 오며 원본을 수정하지 않는다.
public class BattleMonster : CardTarget, IPointerClickHandler
{
    public BattleContext battle;
    public CardEffectResolver effects;
    public string monsterName = "연습 몬스터";
    public float maxHealth = 100f;
    public float health = 100f;
    public float block;
    public float damage = 6f;
    public bool spellAttack;
    public bool boss;
    public TMPro.TMP_Text label;
    public UnityEngine.UI.Image healthBar;
    public UnityEngine.UI.Image selection;

    [Header("패턴 상태 (전투 중 확인용)")]
    public MonsterKind kind = MonsterKind.Practice;
    public int patternIndex;          // 0,1,2 순서로 돈다
    public BattleMonster partner;     // 짝손이 협공 상대 (이름/순번이 아닌 개체 참조)
    public bool pairReady;            // 짝손이: 상대와 협공 준비 완료
    public bool soloReady;            // 짝손이: 혼자 따귀 준비 완료
    public bool heavyReady;           // 광대: 둘째 박 뒤 셋째 박 준비
    public float nextAttackBonus;     // 팻말잡이 관객 호응으로 받은 다음 공격 강화
    public string lastAction = "";
    // 생애 번호. 슬롯을 새 몬스터로 다시 쓸 때마다 1 증가한다. 같은 객체라도 다른 개체로 구분하기 위함.
    public int life;

    private MonsterTestStats stats;
    // 씬에 저장된 연습 몬스터 값. 첫 방에서 다른 몬스터로 바뀐 뒤 다음 전투에서 되돌린다.
    private bool originalSaved;
    private string originalName;
    private float originalMaxHealth, originalDamage;
    private bool originalSpell;

    public override float Health { get { return health; } }
    public override float MaxHealth { get { return maxHealth; } }
    public override float Block { get { return block; } }
    public override bool IsBoss { get { return boss; } }

    void Awake()
    {
        SaveOriginal();
    }

    void SaveOriginal()
    {
        if (originalSaved) return;
        originalSaved = true;
        originalName = monsterName;
        originalMaxHealth = maxHealth;
        originalDamage = damage;
        originalSpell = spellAttack;
    }

    public override bool TakeDamage(float amount, bool ignoreBlock = false)
    {
        if (health <= 0 || amount <= 0) return false;
        if (!ignoreBlock)
        {
            float blocked = Mathf.Min(block, amount);
            block -= blocked;
            amount -= blocked;
        }
        health = Mathf.Max(0, health - amount);
        return health <= 0;
    }

    // 체력·방어·상태·패턴을 처음 상태로. 같은 종류 두 마리도 값이 따로 저장된다.
    public void ResetMonster()
    {
        life++;
        // 새 생애 시작: 다른 짝손이가 이 슬롯의 이전 개체를 협공 상대로 기억하고 있으면 끊는다.
        if (battle != null)
        {
            for (int i = 0; i < battle.enemies.Count; i++)
            {
                BattleMonster other = battle.enemies[i] as BattleMonster;
                if (other != null && other != this && other.partner == this)
                {
                    other.partner = null;
                    other.pairReady = false;
                }
            }
        }
        health = maxHealth;
        block = 0;
        patternIndex = 0;
        partner = null;
        pairReady = soloReady = heavyReady = false;
        nextAttackBonus = 0;
        lastAction = "";
        ClearCardState();
        if (effects != null) effects.ForgetEnemy(this);
    }

    public void SetupPractice()
    {
        SaveOriginal();
        kind = MonsterKind.Practice;
        monsterName = originalName;
        maxHealth = originalMaxHealth;
        damage = originalDamage;
        spellAttack = originalSpell;
        gameObject.SetActive(true);
        ResetMonster();
    }

    public void SetupKind(MonsterKind newKind, MonsterTestStats monsterStats)
    {
        if (newKind == MonsterKind.Practice) { SetupPractice(); return; }
        SaveOriginal();
        kind = newKind;
        stats = monsterStats;
        monsterName = MonsterTestStats.GetName(newKind);
        spellAttack = false;
        switch (newKind)
        {
            case MonsterKind.PairHand: maxHealth = stats.pairHandHealth; break;
            case MonsterKind.SignHolder: maxHealth = stats.signHolderHealth; break;
            case MonsterKind.Clown: maxHealth = stats.clownHealth; break;
        }
        gameObject.SetActive(true);
        ResetMonster();
    }

    // 이번 웨이브에 쓰지 않는 슬롯. 체력0이라 승패·대상 선택에서 빠진다.
    public void HideSlot()
    {
        ResetMonster();
        health = 0;
        gameObject.SetActive(false);
    }

    public void Act()
    {
        if (health <= 0) return;
        // [임시] 몬스터 방어도는 자기 다음 행동이 시작될 때 사라진다.
        block = 0;
        bool spell = kind == MonsterKind.Practice && spellAttack;
        // 상태 처리(지속 피해·기절·브레이크 등)는 행동당 한 번만.
        if (!effects.BeginEnemyAction(this, spell))
        {
            OnActionSkipped();
            return;
        }
        // A trap cancels the next physical attack action before any attack motion/hits.
        if (trap && !spell && CombatPresentationDirector.IsAttackAction(this))
        {
            effects.EnemyHit(this,0,false); // consumes trap and resolves explosive-trap damage once
            OnActionSkipped();
            lastAction = "덫에 차단됨";
            return;
        }
        switch (kind)
        {
            case MonsterKind.PairHand: ActPairHand(); break;
            case MonsterKind.SignHolder: ActSignHolder(); break;
            case MonsterKind.Clown: ActClown(); break;
            default:
                lastAction = (spell ? "주문 " : "공격 ") + damage;
                effects.EnemyHit(this, damage, spell);
                break;
        }
    }

    // 몬스터 턴 시작 때 기록한 생애와 같은 개체가 아직 살아 있는지. 같은 턴에 재사용된 슬롯은 행동하지 않는다.
    public bool IsSameLife(int recordedLife)
    {
        return health > 0 && life == recordedLife;
    }

    // 브레이크·기절·퇴출 등으로 행동을 건너뛰면 그 차례의 패턴도 소비한다.
    void OnActionSkipped()
    {
        lastAction = health > 0 ? "행동 불가" : "쓰러짐";
        if (kind == MonsterKind.PairHand)
        {
            // 협공 준비 뒤 브레이크 등으로 못 움직이면 협공이 취소되어 상대도 헛손질한다.
            pairReady = soloReady = false;
        }
        if (kind == MonsterKind.Clown && heavyReady)
        {
            // 둘째 박 이후 브레이크: 팔이 엇나가 자기 뺨을 친다(실제 피해 없음). 셋째 박을 건너뛰고 첫 박으로.
            heavyReady = false;
            lastAction = "팔이 엇나가 자기 뺨을 침";
            patternIndex = 0;
            return;
        }
        if (kind == MonsterKind.SignHolder)
        {
            patternIndex = (patternIndex + 1) % 2;
            return;
        }
        if (kind != MonsterKind.Practice) patternIndex = (patternIndex + 1) % 3;
    }

    // 공격 타격 1회. 첫 타격에만 관객 호응 강화를 더하고 소모한다[임시].
    void HitPlayer(float amount)
    {
        if (health <= 0) return;
        amount += nextAttackBonus;
        nextAttackBonus = 0;
        effects.EnemyHit(this, amount, false);
    }

    // ---------------- 짝손이 ----------------
    void ActPairHand()
    {
        switch (patternIndex)
        {
            case 0: // 손끝 톡톡: 같은 대상에게 낮은 피해 2회. 각 타격 별도 처리.
                partner = null;
                pairReady = soloReady = false;
                lastAction = "손끝 톡톡";
                for (int i = 0; i < stats.pairTapHits && health > 0 && battle.Health > 0; i++)
                    HitPlayer(stats.pairTapDamage);
                break;

            case 1: // 짝 맞추기: 다른 짝손이가 있으면 협공 준비, 혼자면 따귀 준비.
                if (partner == null || !IsPairCandidate(partner, true)) partner = FindPartner();
                if (partner != null)
                {
                    partner.partner = this;
                    pairReady = true;
                    lastAction = "짝 맞추기 (협공 준비)";
                }
                else
                {
                    soloReady = true;
                    lastAction = "손목을 뒤로 젖힘 (따귀 준비)";
                }
                break;

            case 2: // 짝!
                if (pairReady)
                {
                    if (PartnerCanClap())
                    {
                        lastAction = "짝! (협공)";
                        HitPlayer(stats.pairClapDamage);
                    }
                    else lastAction = "헛손질 (협공 무산)";
                }
                else if (soloReady)
                {
                    lastAction = "짝! (따귀)";
                    HitPlayer(stats.pairSlapDamage);
                }
                else lastAction = "헛손질 (준비 없음)";
                // 준비 표시는 다음 손끝 톡톡에서 지운다. 상대가 같은 턴에 아직 '짝!'을 확인해야 하기 때문.
                break;
        }
        patternIndex = (patternIndex + 1) % 3;
    }

    // 같은 박자(같은 패턴 위치)에 있는 다른 짝손이만 협공 상대가 될 수 있다[임시].
    // 이미 다른 개체와 짝이 된 짝손이는 고르지 않는다.
    bool IsPairCandidate(BattleMonster other, bool allowMine)
    {
        if (other == null || other == this || other.kind != MonsterKind.PairHand) return false;
        if (!other.IsAvailable() || other.breakGauge >= 100) return false;
        if (other.patternIndex != 1 && !(other.pairReady && other.partner == this)) return false;
        if (other.partner == null) return true;
        if (allowMine && other.partner == this) return true;
        BattleMonster otherPartner = other.partner;
        return otherPartner.health <= 0 || otherPartner.kind != MonsterKind.PairHand;
    }

    BattleMonster FindPartner()
    {
        // 나를 먼저 고른 짝손이가 있으면 그쪽과 짝이 된다.
        for (int i = 0; i < battle.enemies.Count; i++)
        {
            BattleMonster other = battle.enemies[i] as BattleMonster;
            if (other != null && other.partner == this && IsPairCandidate(other, true)) return other;
        }
        for (int i = 0; i < battle.enemies.Count; i++)
        {
            BattleMonster other = battle.enemies[i] as BattleMonster;
            if (IsPairCandidate(other, false)) return other;
        }
        return null;
    }

    // 상대가 죽거나 브레이크·퇴출되었거나 준비를 못 했으면 협공 실패.
    bool PartnerCanClap()
    {
        if (partner == null || partner.partner != this || !partner.pairReady) return false;
        if (partner.kind != MonsterKind.PairHand || !partner.IsAvailable()) return false;
        return partner.breakGauge < 100;
    }

    // ---------------- 팻말잡이 (2026.11.21 수정안) ----------------
    void ActSignHolder()
    {
        // [임시] 필드에 짝손이가 없으면 소환이 우선. 소환한 차례는 순환을 진행하지 않는다.
        if (!HasLivingPairHand())
        {
            int summoned = 0;
            for (int i = 0; i < stats.signSummonCount; i++)
                if (battle.SummonMonster(MonsterKind.PairHand) != null) summoned++;
            if (summoned > 0)
            {
                lastAction = "등장 유도 (짝손이 " + summoned + " 소환)";
                return;
            }
        }

        BattleMonster ally;
        if (patternIndex == 0)
        {
            // 손을 들어주세요!: 짝손이 한 명에게 방어도 [임시: 방어도가 가장 낮은 짝손이]
            ally = FindSupportTarget(false);
            if (ally != null) { ally.block += stats.signBlock; lastAction = "손을 들어주세요! (방어 " + stats.signBlock + ")"; }
            else lastAction = "대기 (짝손이 없음)";
        }
        else
        {
            // 관객 호응: 짝손이 한 명의 다음 공격 피해 + [임시: 중첩 없음, 아직 강화 없는 짝손이 우선]
            ally = FindSupportTarget(true);
            if (ally != null)
            {
                ally.nextAttackBonus = Mathf.Max(ally.nextAttackBonus, stats.signAttackBonus);
                lastAction = "관객 호응 (다음 공격 +" + stats.signAttackBonus + ")";
            }
            else lastAction = "대기 (짝손이 없음)";
        }
        patternIndex = (patternIndex + 1) % 2;
    }

    bool HasLivingPairHand()
    {
        for (int i = 0; i < battle.enemies.Count; i++)
        {
            BattleMonster other = battle.enemies[i] as BattleMonster;
            if (other != null && other.kind == MonsterKind.PairHand && other.health > 0) return true;
        }
        return false;
    }

    BattleMonster FindSupportTarget(bool forBonus)
    {
        BattleMonster best = null;
        for (int i = 0; i < battle.enemies.Count; i++)
        {
            BattleMonster other = battle.enemies[i] as BattleMonster;
            if (other == null || other.kind != MonsterKind.PairHand || other.health <= 0) continue;
            if (best == null) { best = other; continue; }
            if (forBonus && best.nextAttackBonus > 0 && other.nextAttackBonus <= 0) best = other;
            if (!forBonus && other.block < best.block) best = other;
        }
        return best;
    }

    // ---------------- 박수 먹는 광대 ----------------
    void ActClown()
    {
        switch (patternIndex)
        {
            case 0: // 첫 박
                heavyReady = false;
                lastAction = "첫 박";
                HitPlayer(stats.clownLightDamage);
                break;
            case 1: // 둘째 박: 방어도 획득 + 강공격 예고
                block += stats.clownBlock;
                heavyReady = true;
                lastAction = "둘째 박 (방어 " + stats.clownBlock + ", 강공격 예고)";
                break;
            case 2: // 셋째 박, 갈채! [임시: 준비가 없으면 첫 박으로 대신한다]
                if (heavyReady) { lastAction = "셋째 박, 갈채!"; HitPlayer(stats.clownHeavyDamage); }
                else { lastAction = "첫 박"; HitPlayer(stats.clownLightDamage); }
                heavyReady = false;
                break;
        }
        patternIndex = (patternIndex + 1) % 3;
    }

    // Same pattern state as Act/NextActionText; no RNG, counters or gameplay state are changed.
    public MonsterIntent NextIntent()
    {
        if (health <= 0 || outsideTurns > 0 || breakGauge >= 100 || stunTurns > 0 || (spellAttack && silenceTurns > 0))
            return new MonsterIntent(MonsterIntentKind.Unavailable);
        if (stats == null && kind != MonsterKind.Practice) return new MonsterIntent(MonsterIntentKind.Unavailable);
        switch (kind)
        {
            case MonsterKind.PairHand:
                if (patternIndex == 0)
                {
                    int hits = stats.pairTapHits;
                    if (hits <= 0) return new MonsterIntent(MonsterIntentKind.Unavailable);
                    float first = stats.pairTapDamage + nextAttackBonus;
                    string amount = first.ToString("0.#");
                    if (hits > 1)
                        amount = nextAttackBonus == 0 ? stats.pairTapDamage.ToString("0.#") + " × " + hits
                            : amount + " + " + stats.pairTapDamage.ToString("0.#") + " × " + (hits - 1);
                    return new MonsterIntent(hits > 1 ? MonsterIntentKind.MultiHit : MonsterIntentKind.Attack, amount);
                }
                if (patternIndex == 1) return new MonsterIntent(MonsterIntentKind.Prepare);
                if (pairReady) return PartnerCanClap()
                    ? new MonsterIntent(MonsterIntentKind.CoordinatedAttack, (stats.pairClapDamage + nextAttackBonus).ToString("0.#"))
                    : new MonsterIntent(MonsterIntentKind.Unavailable);
                return soloReady ? new MonsterIntent(MonsterIntentKind.Attack, (stats.pairSlapDamage + nextAttackBonus).ToString("0.#"))
                    : new MonsterIntent(MonsterIntentKind.Unavailable);
            case MonsterKind.SignHolder:
                if (!HasLivingPairHand()) return new MonsterIntent(MonsterIntentKind.Summon);
                return patternIndex == 0
                    ? new MonsterIntent(MonsterIntentKind.Defend, stats.signBlock.ToString("0.#"), MonsterIntentKind.Support)
                    : new MonsterIntent(MonsterIntentKind.Support, "+" + stats.signAttackBonus.ToString("0.#"));
            case MonsterKind.Clown:
                if (patternIndex == 1) return new MonsterIntent(MonsterIntentKind.Defend, stats.clownBlock.ToString("0.#"), MonsterIntentKind.Prepare);
                if (patternIndex == 2 && heavyReady) return new MonsterIntent(MonsterIntentKind.HeavyAttack, stats.clownHeavyDamage.ToString("0.#"));
                return new MonsterIntent(MonsterIntentKind.Attack, stats.clownLightDamage.ToString("0.#"));
            default:
                return new MonsterIntent(MonsterIntentKind.Attack, damage.ToString("0.#"));
        }
    }

    // 다음 행동 예고 문구. 수치에는 무기 파괴·기세 감소를 반영하지 않는다.
    public string NextActionText()
    {
        if (health <= 0) return "쓰러짐";
        if (outsideTurns > 0) return "극장 밖 · 행동 건너뜀";
        if (breakGauge >= 100) return "브레이크 · 행동 건너뜀";
        if (stunTurns > 0) return "기절 · 행동 건너뜀";
        if (spellAttack && silenceTurns > 0) return "침묵 · 주문 건너뜀";
        if (stats == null && kind != MonsterKind.Practice) return "";
        switch (kind)
        {
            case MonsterKind.PairHand:
                if (patternIndex == 0) return "손끝 톡톡 " + (stats.pairTapDamage + nextAttackBonus) +
                    (stats.pairTapHits > 1 ? " + " + stats.pairTapDamage + " × " + (stats.pairTapHits - 1) : "");
                if (patternIndex == 1) return "짝 맞추기 (준비)";
                if (pairReady) return PartnerCanClap() ? "짝! 협공 " + (stats.pairClapDamage + nextAttackBonus) : "협공 무산 · 헛손질";
                if (soloReady) return "짝! 따귀 " + (stats.pairSlapDamage + nextAttackBonus);
                return "헛손질";
            case MonsterKind.SignHolder:
                if (!HasLivingPairHand()) return "등장 유도 (소환)";
                return patternIndex == 0 ? "손을 들어주세요! (방어 " + stats.signBlock + ")" : "관객 호응 (+" + stats.signAttackBonus + ")";
            case MonsterKind.Clown:
                if (patternIndex == 0) return "첫 박 " + stats.clownLightDamage;
                if (patternIndex == 1) return "둘째 박 (방어 " + stats.clownBlock + ")";
                return heavyReady ? "셋째 박, 갈채! " + stats.clownHeavyDamage : "첫 박 " + stats.clownLightDamage;
            default:
                return (spellAttack ? "주문 " : "공격 ") + damage;
        }
    }

    // HUD가 패턴/협공 판정을 복제하지 않도록 같은 개체에서 읽기 전용 표시 분류를 제공한다.
    public string NextActionCaption()
    {
        if (health <= 0 || outsideTurns > 0 || breakGauge >= 100 || stunTurns > 0 || (spellAttack && silenceTurns > 0))
            return "다음 행동 · 행동 불가";
        if (kind == MonsterKind.PairHand)
        {
            if (patternIndex == 0) return "다음 행동 · 공격 " + (stats != null ? stats.pairTapHits : 0) + "회";
            if (patternIndex == 1) return "다음 행동 · 준비";
            if (pairReady) return PartnerCanClap() ? "다음 행동 · 협공" : "다음 행동 · 협공 무산";
            return soloReady ? "다음 행동 · 공격" : "다음 행동 · 없음";
        }
        if (kind == MonsterKind.SignHolder) return !HasLivingPairHand() ? "다음 행동 · 소환" : "다음 행동 · 아군 지원";
        if (kind == MonsterKind.Clown && patternIndex == 1) return "다음 행동 · 방어 · 강공격 예고";
        return kind == MonsterKind.Clown && patternIndex == 2 && heavyReady ? "다음 행동 · 강공격" : "다음 행동 · 공격";
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left && IsAvailable())
            battle.SelectedTarget = this;
    }

    void Update()
    {
        if (label != null)
        {
            label.text = monsterName + "\n체력 " + health.ToString("0.#") + "/" + maxHealth +
                "   방어 " + block + "\n다음: " + NextActionText() +
                "\n브레이크 " + breakGauge + "  화상 " + burnTurns + "  중독 " + poisonTurns;
            if (health <= 0) label.text = monsterName + "\n쓰러짐";
        }
        if (healthBar != null) healthBar.fillAmount = maxHealth > 0 ? health / maxHealth : 0;
        if (selection != null)
            selection.color = battle.SelectedTarget == this && IsAvailable()
                ? new Color(0.65f, 0.47f, 0.22f) : new Color(0.25f, 0.2f, 0.17f);
    }
}
